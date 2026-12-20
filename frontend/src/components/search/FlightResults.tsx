"use client";
import { useEffect, useState, useTransition } from "react";
import Link from "next/link";
import { useParams, useRouter, useSearchParams } from "next/navigation";
import { ArrowRight, Plane, Search, Info } from "lucide-react";
import { useDictionary } from "@/i18n/context";
import { parseTrip, paramsFor, refine, type Trip } from "@/lib/flightSearch";
import {
  searchFlights,
  SearchError,
  type FlightPage,
} from "@/data/services/search";
import FareSummary from "./FareSummary";

const button =
  "rounded-lg bg-blue-700 text-white font-bold px-4 py-3 hover:bg-blue-800 disabled:opacity-40";

export default function FlightResults() {
  const { lang } = useParams();
  const params = useSearchParams();
  const trip = parseTrip(params);
  const { flightSearch: t, searchForm: f } = useDictionary().landingPage;
  return (
    <main className="min-h-screen bg-slate-50 text-slate-900 pb-16">
      <title>{t.title}</title>
      <header className="bg-gradient-to-br from-blue-900 via-blue-800 to-indigo-900 text-white pt-8 pb-16">
        <div className="max-w-5xl mx-auto px-4">
          <div className="flex justify-between gap-3 items-center mb-8">
            <h1 className="font-bold flex items-center gap-2">
              <Plane aria-hidden />
              {t.title}
            </h1>
            <Link
              href={"/" + lang + "#flight-search"}
              className="rounded-full border border-blue-300 px-4 py-2 text-sm font-bold hover:bg-white/10"
            >
              <Search className="inline me-2" size={16} />
              {t.newSearch}
            </Link>
          </div>
          {trip && (
            <>
              <h2 className="flex flex-wrap items-center gap-3 font-bold text-2xl sm:text-4xl break-words">
                <bdi>{trip.fromLabel || f.from}</bdi>
                <ArrowRight className="rtl:rotate-180 text-blue-200" />
                <bdi>{trip.toLabel || f.to}</bdi>
              </h2>
              <p className="mt-4 text-blue-100">
                <bdi>{trip.date} UTC</bdi> · {f.passengers} {trip.passengers}
              </p>
            </>
          )}
        </div>
      </header>
      <div className="max-w-5xl mx-auto px-4 -mt-9">
        {trip ? (
          <Results key={params.toString()} trip={trip} />
        ) : (
          <p role="alert" className="bg-white rounded-xl p-6 shadow-sm">
            {t.invalid}
          </p>
        )}
      </div>
    </main>
  );
}

function Results({ trip }: { trip: Trip }) {
  const { lang } = useParams<{ lang: string }>();
  const { flightSearch: t, searchForm: f } = useDictionary().landingPage;
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [data, setData] = useState<FlightPage>();
  const [error, setError] = useState("");
  const [invalid, setInvalid] = useState(false);
  const [attempt, retry] = useState(0);
  const [selected, setSelected] = useState("");
  const format = new Intl.DateTimeFormat(lang, {
    dateStyle: "medium",
    timeStyle: "short",
    timeZone: "UTC",
  });
  const stamp = (value: string) => (
    <time dateTime={value}>{format.format(new Date(value))} UTC</time>
  );

  useEffect(() => {
    const controller = new AbortController();
    searchFlights(trip, controller.signal)
      .then((page) => {
        if (!controller.signal.aborted) setData(page);
      })
      .catch((reason) => {
        if (controller.signal.aborted) return;
        const status = reason instanceof SearchError ? reason.status : 0;
        setError(
          status === 400
            ? t.invalid
            : status === 429
              ? t.throttle
              : t.unavailable,
        );
      });
    return () => controller.abort();
  }, [trip, attempt, t]);

  function navigate(next: Trip) {
    const params = paramsFor(next);
    if (!parseTrip(params)) {
      setInvalid(true);
      return;
    }
    setInvalid(false);
    setSelected("");
    startTransition(() =>
      router.push("/" + lang + "/flights?" + params, { scroll: false }),
    );
  }

  return (
    <>
      <form
        className="bg-white p-5 shadow-md rounded-2xl text-sm font-semibold"
        onSubmit={(event) => {
          event.preventDefault();
          const fields = new FormData(event.currentTarget);
          const get = (key: string) =>
            String(fields.get(key)).trim() || undefined;
          navigate(
            refine(trip, {
              sort: get("sort") as Trip["sort"],
              minPrice: get("minPrice"),
              maxPrice: get("maxPrice"),
              cabin: get("cabin"),
            }),
          );
        }}
      >
        <fieldset
          disabled={pending}
          className="grid min-w-0 grid-cols-2 lg:grid-cols-5 gap-4 items-end [&_label]:min-w-0 [&_select]:bg-white [&_select]:h-11 [&_select]:border [&_select]:rounded-lg [&_select]:px-2 [&_select]:mt-2 [&_select]:w-full"
        >
          <label className="col-span-2 lg:col-span-1">
            {t.cabin}
            <select name="cabin" defaultValue={trip.cabin}>
              <option value="">{t.any}</option>
              {t.classes.map((name, i) => (
                <option key={name} value={i}>
                  {name}
                </option>
              ))}
            </select>
          </label>
          {(["minPrice", "maxPrice"] as const).map((key) => (
            <label key={key}>
              {key === "minPrice" ? t.min : t.max}
              <input
                className="mt-2 border rounded-lg h-11 px-3 w-full min-w-0"
                inputMode="decimal"
                name={key}
                placeholder="0.00"
                defaultValue={trip[key]}
              />
            </label>
          ))}
          <label>
            {t.sort}
            <select name="sort" defaultValue={trip.sort}>
              {["departure", "priceAsc", "priceDesc"].map((mode) => (
                <option key={mode} value={mode}>
                  {t[mode as Trip["sort"]]}
                </option>
              ))}
            </select>
          </label>
          <button className={button}>{t.apply}</button>
        </fieldset>
        {invalid && (
          <p role="alert" className="text-red-700 mt-3">
            {t.range}
          </p>
        )}
      </form>
      {error ? (
        <div role="alert" className="text-center p-10 space-y-5">
          <p>{error}</p>
          <button
            className={button}
            onClick={() => {
              setError("");
              retry(attempt + 1);
            }}
          >
            {t.retry}
          </button>
        </div>
      ) : !data || pending ? (
        <p role="status" className="text-center p-10">
          {t.loading}
        </p>
      ) : (
        <>
          <div className="my-6 flex flex-wrap gap-3 text-sm text-slate-600 justify-between">
            <p>
              <Info className="inline me-2 text-blue-700" size={16} />
              {t.snapshot}
            </p>
            <p>
              {t.updated} · {stamp(data.projectionAsOfUtc)}
            </p>
          </div>
          {!data.items.length && (
            <div role="status" className="text-center py-12">
              <h3 className="font-bold text-xl mb-2">{t.empty}</h3>
              {t.emptyHint}
            </div>
          )}
          {data.items.map((flight) => {
            const key = (type: number) => flight.flightId + "-" + type;
            const choice = flight.cabins.find(
              (c) => selected === key(c.classType),
            );
            return (
              <article
                key={flight.flightId}
                className="bg-white p-5 sm:p-7 rounded-2xl border border-slate-200 shadow-sm mb-5"
              >
                <h3 className="font-bold text-lg text-blue-900">
                  {flight.airline}{" "}
                  <bdi className="text-sm bg-blue-50 px-2 py-1 rounded-md ms-2">
                    {flight.flightNumber}
                  </bdi>
                </h3>
                <div className="grid sm:grid-cols-[1fr_auto_1fr] items-center gap-3 my-5">
                  {(
                    [
                      ["departure", f.departure],
                      ["arrival", t.arrival],
                    ] as const
                  ).map(([side, label]) => (
                    <div
                      key={side}
                      className="last:sm:col-start-3 last:sm:text-end"
                    >
                      <p className="text-sm text-slate-500">{label}</p>
                      <p className="font-bold text-lg">
                        {
                          flight[
                            (side + "Airport") as
                              | "departureAirport"
                              | "arrivalAirport"
                          ]
                        }
                      </p>
                      {stamp(
                        side === "departure"
                          ? flight.departureUtc
                          : flight.arrivalUtc,
                      )}
                    </div>
                  ))}
                  <Plane className="hidden sm:block row-start-1 col-start-2 rotate-45 rtl:-scale-x-100 text-blue-500" />
                </div>
                <div className="grid gap-3 sm:grid-cols-3 border-t border-dashed pt-5">
                  {flight.cabins.map((cabin) => (
                    <button
                      key={cabin.classType}
                      aria-expanded={choice === cabin}
                      onClick={() =>
                        setSelected(
                          choice === cabin ? "" : key(cabin.classType),
                        )
                      }
                      className="text-start border border-blue-200 hover:bg-blue-50 aria-expanded:border-blue-700 aria-expanded:bg-blue-50 p-4 rounded-xl"
                    >
                      <strong className="block text-blue-800">
                        {t.classes[cabin.classType]}
                      </strong>
                      <span className="text-sm text-slate-600">
                        {t.seats} {cabin.availableSeats}
                      </span>
                      <span className="block mt-2 text-sm">
                        <strong className="text-xl me-2 tabular-nums">
                          {cabin.unitPrice}
                        </strong>
                        {t.unit}
                      </span>
                    </button>
                  ))}
                </div>
                {choice && (
                  <FareSummary cabin={choice} passengers={trip.passengers} />
                )}
              </article>
            );
          })}
          {(trip.page > 1 || data.hasNext) && (
            <nav className="flex items-center justify-between gap-2 text-sm">
              <button
                className={button}
                disabled={trip.page === 1}
                onClick={() => navigate({ ...trip, page: trip.page - 1 })}
              >
                {t.previous}
              </button>
              {t.page} {trip.page}
              <button
                className={button}
                disabled={
                  !data.hasNext || (trip.page + 1) * trip.pageSize > 1000
                }
                onClick={() => navigate({ ...trip, page: trip.page + 1 })}
              >
                {t.next}
              </button>
            </nav>
          )}
        </>
      )}
    </>
  );
}
