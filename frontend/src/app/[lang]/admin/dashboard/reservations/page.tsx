import { ReservationsTable } from "@/components/dashboard/admin-tables";
import Sidebar from "@/components/dashboard/sidebar";
import withPageDictionary from "@/i18n/hoc";

function Page() {
  return (
    <section className="flex items-center">
      <aside>
        <Sidebar />
      </aside>
      <div>
        <ReservationsTable />
      </div>
    </section>
  );
}

export default withPageDictionary(Page);
