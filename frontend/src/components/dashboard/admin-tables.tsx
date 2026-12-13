"use client";

import { useEffect, useState } from "react";
import type { ColumnDef } from "@tanstack/react-table";
import { getUsers } from "@/data/actions/userActions";
import { getReservations } from "@/data/actions/reservationActions";
import { columns as users } from "./columns/users-columns";
import { columns as reservations } from "./columns/reservations-columns";
import DataTable from "./data-table";
import { ListStatus } from "./list-status";

function AdminTable<T>({ load, columns }: {
  load: () => Promise<T[]>;
  columns: ColumnDef<T>[];
}) {
  const [rows, setRows] = useState<T[]>();
  const [error, setError] = useState<unknown>();

  useEffect(() => {
    let active = true;
    load().then(
      data => { if (active) setRows(data); },
      reason => { if (active) setError(reason); },
    );
    return () => { active = false; };
  }, [load]);

  return rows ? <DataTable columns={columns} data={rows} /> : <ListStatus error={error} />;
}

export function UsersTable() {
  return <AdminTable load={getUsers} columns={users} />;
}

export function ReservationsTable() {
  return <AdminTable load={getReservations} columns={reservations} />;
}
