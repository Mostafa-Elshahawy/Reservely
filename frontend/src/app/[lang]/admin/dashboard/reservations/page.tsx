import { columns } from "@/components/dashboard/columns/reservations-columns";
import DataTable from "@/components/dashboard/data-table";
import Sidebar from "@/components/dashboard/sidebar";
import { getReservations } from "@/data/actions/reservationActions";
import withPageDictionary from "@/i18n/hoc";

async function Page() {
  const reservations = await getReservations();

  return (
    <section className="flex items-center">
      <aside>
        <Sidebar />
      </aside>
      <div>
        <DataTable columns={columns} data={reservations ?? []} />
      </div>
    </section>
  );
}

export default withPageDictionary(Page);
