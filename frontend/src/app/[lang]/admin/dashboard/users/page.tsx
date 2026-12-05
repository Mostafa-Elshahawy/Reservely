import { columns } from "@/components/dashboard/columns/users-columns";
import DataTable from "@/components/dashboard/data-table";
import Sidebar from "@/components/dashboard/sidebar";
import { getUsers } from "@/data/actions/userActions";
import withPageDictionary from "@/i18n/hoc";

async function Page() {
  const users = await getUsers();

  return (
    <section className="flex items-center">
      <aside>
        <Sidebar />
      </aside>
      <div>
        <DataTable columns={columns} data={users ?? []} />
      </div>
    </section>
  );
}

export default withPageDictionary(Page);
