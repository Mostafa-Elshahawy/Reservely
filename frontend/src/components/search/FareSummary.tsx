import { useDictionary } from "@/i18n/context";
import { fareTotal } from "@/lib/flightSearch";
import type { Cabin } from "@/data/services/search";

export default function FareSummary({
  cabin,
  passengers,
}: {
  cabin: Cabin;
  passengers: number;
}) {
  const t = useDictionary().landingPage.flightSearch;
  return (
    <div
      role="status"
      className="bg-blue-50 text-blue-950 p-5 mt-4 rounded-xl flex flex-wrap gap-4 items-center justify-between"
    >
      <div>
        <strong>{t.classes[cabin.classType]}</strong>
        <p dir="ltr" className="tabular-nums">
          {passengers} × {cabin.unitPrice}
        </p>
      </div>
      <div className="sm:text-end">
        {t.total}{" "}
        <strong className="text-xl ms-2">
          {fareTotal(cabin.unitPrice, passengers)}
        </strong>
        <p className="text-sm">{t.noHold}</p>
      </div>
    </div>
  );
}
