"use client";

import type { ColumnDef } from "@tanstack/react-table";

import type { User } from "@/data/models";

export type { User } from "@/data/models";

export const columns: ColumnDef<User>[] = [
  { accessorKey: "fullName", header: "Name" },
  { accessorKey: "email", header: "Email" },
  { accessorKey: "roles", header: "Roles", cell: ({ row }) => row.original.roles.join(", ") },
];
