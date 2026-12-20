"use client";
import { useEffect, useState, useId, useRef } from "react";
import { useParams } from "next/navigation";
import { MapPin } from "lucide-react";
import { useDictionary } from "@/i18n/context";
import type { Locale } from "@/i18n/config";
import { suggestCities, SearchError, type City } from "@/data/services/search";

type Props = {
  label: string;
  placeholder: string;
  value: City | null;
  onChange: (city: City | null) => void;
};

export default function CityPicker({
  label,
  placeholder,
  value,
  onChange,
}: Props) {
  const { lang } = useParams<{ lang: Locale }>();
  const t = useDictionary().landingPage.flightSearch;
  const id = useId();
  const list = id + "-list";
  const sequence = useRef(0);
  const [text, setText] = useState("");
  const [lookup, setLookup] = useState<{ q: string; request: number } | null>(
    null,
  );
  const open = !!lookup;
  const [active, setActive] = useState(-1);
  const [items, setItems] = useState<City[]>([]);
  const [message, setMessage] = useState("");
  function close() {
    sequence.current++;
    setLookup(null);
    setItems([]);
    setActive(-1);
  }
  function select(city: City) {
    onChange(city);
    setText(city.label);
    close();
  }
  function edit(next: string) {
    close();
    setText(next);
    onChange(null);
    const q = next.normalize("NFC").trim().replace(/\s+/gu, " ");
    const length = Array.from(q).length;
    const valid = length >= 2 && length <= 64;
    setMessage(valid ? t.loading : length < 2 ? t.hint : t.cityLength);
    setLookup({ q: valid ? q : "", request: sequence.current });
  }

  useEffect(() => {
    if (!lookup?.q) return;
    const { q, request } = lookup;
    const controller = new AbortController();
    const timer = setTimeout(async () => {
      try {
        const cities = await suggestCities(q, lang, controller.signal);
        if (request !== sequence.current) return;
        setItems(cities);
        setMessage(cities.length ? "" : t.noCities);
      } catch (error) {
        if (controller.signal.aborted || request !== sequence.current) return;
        const status = error instanceof SearchError ? error.status : 0;
        setMessage(
          status === 400
            ? t.cityLength
            : status === 429
              ? t.throttle
              : t.unavailable,
        );
      }
    }, 250);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [lookup, lang, t]);
  return (
    <div className="relative">
      <label htmlFor={id} className="flex gap-2 items-center">
        <MapPin size={16} className="text-blue-600" />
        {label}
      </label>
      <input
        id={id}
        role="combobox"
        aria-autocomplete="list"
        autoComplete="off"
        placeholder={placeholder}
        value={text}
        aria-expanded={open}
        aria-controls={list}
        aria-activedescendant={active >= 0 ? list + active : undefined}
        onFocus={() => {
          if (!value && text) edit(text);
        }}
        onBlur={close}
        onChange={(e) => edit(e.target.value)}
        onKeyDown={(e) => {
          if (e.nativeEvent.isComposing) return;
          if (e.key === "Escape") close();
          if (e.key === "Enter" && items[active]) {
            e.preventDefault();
            select(items[active]);
          }
          if (e.key === "ArrowDown" || e.key === "ArrowUp") {
            e.preventDefault();
            if (!open && !value) edit(text);
            if (items.length)
              setActive(
                e.key === "ArrowDown"
                  ? (active + 1) % items.length
                  : active <= 0
                    ? items.length - 1
                    : active - 1,
              );
          }
        }}
      />
      <div
        hidden={!open}
        className="absolute z-30 w-full mt-2 rounded-xl bg-white shadow-xl border text-sm overflow-hidden"
      >
        <div role="status" className="empty:hidden p-3 text-slate-600">
          {open && message}
        </div>
        <ul id={list} role="listbox" aria-label={label}>
          {items.map((city, i) => (
            <li
              key={city.id}
              role="option"
              id={list + i}
              aria-selected={active === i}
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => select(city)}
              className="p-3 cursor-pointer hover:bg-blue-50 aria-selected:bg-blue-100 aria-selected:text-blue-900"
            >
              <bdi>{city.label}</bdi>
            </li>
          ))}
        </ul>
      </div>
    </div>
  );
}
