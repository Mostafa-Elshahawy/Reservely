"use client";

import type { ColumnDef } from "@tanstack/react-table";

import type { Flight } from "@/data/models";

export type { Flight } from "@/data/models";

export const columns: ColumnDef<Flight>[] = [
  { accessorKey: "flightNumber", header: "Flight" },
  { accessorKey: "airline", header: "Airline" },
  { accessorKey: "departureCity", header: "From" },
  { accessorKey: "arrivalCity", header: "To" },
  { accessorKey: "status", header: "Status" },
];
