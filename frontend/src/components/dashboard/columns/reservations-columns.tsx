"use client";

import type { ColumnDef } from "@tanstack/react-table";

import type { Reservation } from "@/data/models";

export type { Reservation } from "@/data/models";

export const columns: ColumnDef<Reservation>[] = [
  { accessorKey: "flightNumber", header: "Flight" },
  { accessorKey: "numberOfSeats", header: "Seats" },
  { accessorKey: "reservationStatus", header: "Status" },
  { accessorKey: "reservationDate", header: "Reserved at" },
];
