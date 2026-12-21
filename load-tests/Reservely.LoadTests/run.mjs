import { randomUUID } from 'node:crypto';
import { setTimeout as pause } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';
import { cpus, totalmem } from 'node:os';

export function target(value) {
  if (value !== 'http://127.0.0.1:5000') throw new Error('Select the disposable loopback Gateway explicitly.');
  return value;
}

function bounded(n, max) {
  if (!Number.isSafeInteger(n) || n < 1 || n > max) throw new Error('Invalid workload bounds.');
  return n;
}

export function summary(samples) {
  const times = samples.map(s => s.ms).sort((a,b) => a - b);
  const percentile = q => times.length ? Number(times[Math.ceil(q * times.length) - 1].toFixed(2)) : null;
  const count = result => samples.filter(s => s.result === result).length;
  return { total: samples.length, p50: percentile(.5), p95: percentile(.95), p99: percentile(.99),
    confirmed: count('confirmed'), soldOut: count('sold_out'), errors: count('error'),
    throttled: samples.filter(s => s.status === 429).length };
}

async function read(send, path) {
  const response = await send(path);
  if (response.status !== 200) throw new Error('Preflight read failed. Check service readiness.');
  return response.json();
}

async function seed(send, token, seats) {
  if (!token) throw new Error('A disposable admin token is required.');
  const departure = new Date();
  departure.setUTCDate(departure.getUTCDate() + 7);
  departure.setUTCHours(10,0,0,0);
  const flightNumber = 'LAB' + randomUUID().slice(0, 6);
  const response = await send('/api/flight/create', {
    method: 'POST', headers: {Authorization: 'Bearer ' + token, 'Content-Type':'application/json'},
    body: JSON.stringify({ airline:'Reservely Lab', flightNumber, departureLounge:1, arrivalLounge:1,
      departureAirportId:1, arrivalAirportId:2, departureTime:departure,
      arrivalTime:new Date(+departure + 10800000), status:0,
      flightClasses:[{classType:0,totalSeats:seats,price:125}] })
  });
  const match = response.headers.get('location')?.match(/^\/api\/flight\/get\/(\d+)$/);
  if (response.status !== 201 || !match) throw new Error('Seed failed. Verify the fixture and account before retrying.');
  return {flightId: Number(match[1]), flightNumber, seats, departure};
}

export async function run(send, { scenario, flightId, count, concurrency, token }) {
  bounded(count, 10000);
  bounded(concurrency, 64);
  bounded(flightId, 2147483647);
  const writes = scenario === 'hot' || scenario === 'mixed';
  if (!['browse','cached','mixed','hot'].includes(scenario) || (writes && !token))
    throw new Error('Check scenario and synthetic user credentials.');
  const flightPath = '/api/flight/get/' + flightId;
  const flight = await read(send, flightPath);
  const cabin = flight.flightClasses.find(c => c.classType === 0);
  if (flight.airline !== 'Reservely Lab' || !flight.flightNumber.startsWith('LAB') ||
      !cabin || cabin.availableSeats !== cabin.totalSeats || cabin.availableSeats < 1)
    throw new Error('Use a fresh, unused lab flight.');
  if (scenario === 'hot' && count <= cabin.availableSeats)
    throw new Error('Contention requires more requests than seats.');

  let search;
  if (scenario !== 'hot') {
    async function city(name) {
      const page = await read(send, '/api/search/cities?q=' + encodeURIComponent(name) + '&lang=en');
      const hit = page.items.find(i => i.city === name);
      if (!hit) throw new Error('Wait for the Search projection.');
      return encodeURIComponent(hit.id);
    }
    search = '/api/search/flights?from=' + await city(flight.departureCity) + '&to=' +
      await city(flight.arrivalCity) + '&date=' + flight.departureTime.slice(0,10);
    const warm = await read(send, search + '&passengers=1');
    if (!warm.items.some(item => item.flightId === flightId)) throw new Error('Seed missing from first Search page.');
  }

  async function book() {
    const headers = {Authorization:'Bearer ' + token, 'Content-Type':'application/json', 'Idempotency-Key':randomUUID()};
    const body = JSON.stringify({flightId, numberOfSeats:1, flightClassType:0, expectedPrice:cabin.price});
    for (let attempt = 0; ; attempt++) {
      const response = await send('/api/reservations', {method:'POST', headers, body});
      const status = response.status;
      if (status === 201) {
        const location = response.headers.get('location');
        await response.arrayBuffer();
        return {status, result: /^\/api\/reservations\/\d+$/.test(location) ? 'confirmed' : 'error', location};
      }
      if (status === 409 && (await response.json()).code === 'sold_out') return {status, result:'sold_out'};
      if (!response.bodyUsed) await response.arrayBuffer();
      if (status !== 202 || attempt >= 2) return {status, result:'error'};
      const wait = Number(response.headers.get('retry-after') ?? '2');
      if (!(wait >= 1 && wait <= 10)) return {status, result:'error'};
      await pause(wait * 1000);
    }
  }

  async function browse(i) {
    const variation = scenario === 'cached' ? '&passengers=1'
      : '&passengers=' + (1 + i%9) + '&sort=' + ['priceAsc','priceDesc','departure'][Math.floor(i/9)%3];
    const response = await send(search + variation);
    const status = response.status;
    if (status === 200 && Array.isArray((await response.json()).items)) return {status, result:'ok'};
    if (!response.bodyUsed) await response.arrayBuffer();
    return {status, result:'error'};
  }

  const samples = [];
  const startedUtc = new Date();
  const start = performance.now();
  let cursor = 0;
  async function worker() {
    while (cursor < count) {
      const i = cursor++;
      const operation = scenario === 'hot' || (scenario === 'mixed' && i%5 === 0) ? 'booking' : 'search';
      const before = performance.now();
      let sample;
      try { sample = operation === 'booking' ? await book() : await browse(i); }
      catch { sample = {result:'error',status:0}; }
      samples.push({...sample, operation, ms:performance.now()-before});
    }
  }
  await Promise.all(Array.from({length:Math.min(concurrency,count)}, worker));
  const duration = (performance.now() - start)/1000;
  const totals = summary(samples);
  const unique = new Set(samples.filter(s => s.result === 'confirmed').map(s => s.location)).size;
  const final = await read(send, flightPath);
  const remaining = final.flightClasses.find(c => c.classType === 0).availableSeats;
  const oversells = Math.max(0, totals.confirmed - cabin.availableSeats, -remaining);
  return {scenario, flightId, startedUtc, durationSeconds:duration, concurrency, operationsPerSecond:count/duration,
    ...totals, booking:summary(samples.filter(s => s.operation === 'booking')),
    search:summary(samples.filter(s => s.operation === 'search')),
    initialSeats:cabin.availableSeats, remaining, oversells,
    valid:!totals.errors && !oversells && unique === totals.confirmed &&
      remaining === cabin.availableSeats - unique && (scenario !== 'hot' || remaining === 0)};
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const env = process.env;
    const origin = target(env.RESERVELY_LOAD_TARGET);
    const [scenario, id, count = '40', concurrency = '4'] = process.argv.slice(2);
    if (['seed','mixed','hot'].includes(scenario) && env.RESERVELY_LOAD_WRITES !== 'disposable')
      throw new Error('Writes require explicit opt-in.');
    const send = (path, options) => fetch(origin + path, {...options, redirect:'error', signal:AbortSignal.timeout(15000)});
    if (scenario === 'seed') {
      console.log(JSON.stringify(await seed(send, env.LAB_ADMIN_TOKEN, bounded(Number(id),10000))));
    } else {
      const sha = execFileSync('git', ['rev-parse','HEAD'], {encoding:'utf8'}).trim();
      const result = await run(send, {scenario, flightId:Number(id), count:Number(count),
        concurrency:Number(concurrency), token:env.LAB_USER_TOKEN});
      console.log(JSON.stringify({sha, client:{node:process.version,cpu:cpus()[0]?.model,ramBytes:totalmem()},
        latencyUnit:'ms', ...result}, null, 2));
      if (!result.valid) process.exitCode = 1;
    }
  } catch (error) {
    console.error(error instanceof Error && error.constructor === Error ? error.message : 'Lab run failed. Check the fixture and API.');
    process.exitCode = 1;
  }
}
