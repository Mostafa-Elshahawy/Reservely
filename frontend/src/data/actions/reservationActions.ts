"use client";

import { authenticatedGet } from "../../lib/authClient";
import type { Reservation } from "../models";

export const getReservations = () => authenticatedGet<Reservation[]>("/reservation/all");
