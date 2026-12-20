"use client";
import { useState } from "react";
import { useParams, useRouter } from "next/navigation";
import { Calendar, Users, ArrowRight } from "lucide-react";
import { useDictionary } from "@/i18n/context";
import type { City } from "@/data/services/search";
import { todayUtc, paramsFor, parseTrip } from "@/lib/flightSearch";
import CityPicker from "@/components/search/CityPicker";

export default function SearchForm() {
  const { searchForm: t, flightSearch: s } = useDictionary().landingPage;
  const [from, setFrom] = useState<City | null>(null);
  const [to, setTo] = useState<City | null>(null);
  const [invalid, setInvalid] = useState(false);
  const router = useRouter();
  const { lang } = useParams();
  return (
    <section
      id="flight-search"
      tabIndex={-1}
      className="py-20 bg-gray-50 text-gray-900 px-4"
    >
      <div className="text-center mb-10">
        <h2 className="text-3xl sm:text-4xl font-bold mb-4">{t.title}</h2>
        <p className="text-lg text-gray-600">{s.hint}</p>
      </div>
      <form
        className="bg-white rounded-2xl shadow-xl p-6 sm:p-8 max-w-5xl mx-auto"
        onChange={() => setInvalid(false)}
        onSubmit={(event) => {
          event.preventDefault();
          const fields = new FormData(event.currentTarget);
          const trip = {
            from: from?.id ?? "",
            to: to?.id ?? "",
            fromLabel: from?.label,
            toLabel: to?.label,
            date: String(fields.get("date")),
            passengers: Number(fields.get("passengers")),
            page: 1,
            pageSize: 20,
            sort: "departure",
          } as const;
          const params = paramsFor(trip);
          if (!parseTrip(params)) {
            setInvalid(true);
            return;
          }
          router.push("/" + lang + "/flights?" + params);
        }}
      >
        <div className="grid sm:grid-cols-2 lg:grid-cols-4 gap-5 mb-6 text-sm font-semibold text-gray-700 [&_input]:w-full [&_select]:w-full [&_input]:mt-2 [&_select]:mt-2 [&_input]:p-3 [&_select]:p-3 [&_input]:border [&_select]:border [&_input]:rounded-lg [&_select]:rounded-lg [&_input]:h-12 [&_select]:h-12 [&_select]:bg-white">
          <CityPicker
            label={t.from}
            placeholder={t.fromPlaceholder}
            value={from}
            onChange={setFrom}
          />
          <CityPicker
            label={t.to}
            placeholder={t.toPlaceholder}
            value={to}
            onChange={setTo}
          />
          <label>
            <span className="flex gap-2 items-center">
              <Calendar size={16} className="text-blue-600" />
              {t.departure} (UTC)
            </span>
            <input type="date" name="date" required min={todayUtc()} />
          </label>
          <label>
            <span className="flex gap-2 items-center">
              <Users size={16} className="text-blue-600" />
              {t.passengers}
            </span>
            <select name="passengers">
              {Array.from({ length: 9 }, (_, i) => (
                <option key={i}>{i + 1}</option>
              ))}
            </select>
          </label>
        </div>
        {invalid && (
          <p role="alert" className="mb-4 text-red-700">
            {s.invalid}
          </p>
        )}
        <button
          type="submit"
          className="w-full bg-gradient-to-r from-blue-600 to-indigo-600 text-white py-4 rounded-xl font-semibold text-lg hover:from-blue-700 hover:to-indigo-700 shadow-lg"
        >
          {t.searchButton}
          <ArrowRight className="inline w-5 h-5 ms-2 rtl:rotate-180" />
        </button>
      </form>
    </section>
  );
}
