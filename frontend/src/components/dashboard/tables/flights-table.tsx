import DataTable from "@/components/dashboard/data-table";
import { columns } from "@/components/dashboard/columns/flights-columns";
import { getFlights } from "@/data/actions/flightActions";

export default async function FlightsTable() {
  const flights = await getFlights();

  return <DataTable columns={columns} data={flights?.items ?? []} />;
}
