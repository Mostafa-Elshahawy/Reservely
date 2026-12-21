import test from 'node:test';
import assert from 'node:assert/strict';
import { run, summary, target } from './run.mjs';

test('only the isolated loopback gateway is allowed', () => {
  assert.equal(target('http://127.0.0.1:5000'), 'http://127.0.0.1:5000');
  for (const host of ['https://example.com', 'http://localhost:5000', 'http://127.0.0.1:5000@evil.test', undefined])
    assert.throws(() => target(host));
});

test('nearest-rank latency and expected inventory conflicts', () => {
  const data = Array.from({length: 100}, (_, i) => ({ms: 100 - i, result: i ? 'ok' : 'sold_out'}));
  const s = summary(data);
  assert.deepEqual([s.p50, s.p95, s.p99, s.soldOut, s.errors], [50, 95, 99, 1, 0]);
});

const flight = { id: 1, airline: 'Reservely Lab', flightNumber: 'LAB42',
  departureTime: '2035-06-01T08:00:00Z', departureCity: 'Cairo', arrivalCity: 'London',
  flightClasses: [{classType: 0, price: 125, availableSeats: 2, totalSeats: 2}] };

function lab(oversell = false) {
  let seats = 2;
  const keys = new Set();
  return async (path, options) => {
    if (path.startsWith('/api/flight/get/'))
      return Response.json({...flight, flightClasses: [{...flight.flightClasses[0], availableSeats: seats}]});
    if (path.startsWith('/api/search/cities')) return Response.json({items: [{city: 'Cairo', id:'ca'}, {city:'London', id:'lo'}]});
    if (path.startsWith('/api/search/flights')) return Response.json({items: [{flightId: 1}]});
    assert.equal(path, '/api/reservations');
    const key = options.headers['Idempotency-Key'];
    assert.ok(key && !keys.has(key));
    keys.add(key);
    if (seats === 0 && !oversell) return Response.json({code:'sold_out'}, {status:409});
    seats--;
    return new Response(null, {status:201, headers:{location:'/api/reservations/' + keys.size}});
  };
}

for (const scenario of ['cached','browse','mixed','hot']) {
  test(scenario + ' has bounded operations and checks remaining seats', async () => {
    const result = await run(lab(), {scenario, count:10, concurrency:3, flightId:1, token:'synthetic'});
    assert.equal(result.total, 10);
    assert.equal(result.errors, 0);
    assert.equal(result.confirmed, ['mixed','hot'].includes(scenario) ? 2 : 0);
    assert.equal(result.soldOut, scenario === 'hot' ? 8 : 0);
    assert.equal(result.valid, true);
    assert.ok(!JSON.stringify(result).includes('synthetic'));
  });
}

test('overselling fails the run', async () => {
  const result = await run(lab(true), {scenario:'hot', count:10, concurrency:3, flightId:1, token:'synthetic'});
  assert.equal(result.oversells, 8);
  assert.equal(result.valid, false);
});

test('write workloads require a synthetic user and reject oversized runs before sending', async () => {
  for (const overrides of [{token:''},{count:10001},{concurrency:65},{flightId:-1}]) {
    let attempts = 0;
    await assert.rejects(run(() => { attempts++; }, {scenario:'hot', flightId:1, token:'test', count:20, concurrency:2, ...overrides}));
    assert.equal(attempts,0);
  }
});
