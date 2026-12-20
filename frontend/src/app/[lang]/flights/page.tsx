import { Suspense } from "react";
import withPageDictionary from "@/i18n/hoc";
import FlightResults from "@/components/search/FlightResults";
import Loading from "./loading";

export default withPageDictionary(function Page() {
  return (
    <Suspense fallback={<Loading />}>
      <FlightResults />
    </Suspense>
  );
});
