import { describe, expectTypeOf, it } from "vitest";

import type {
  CreateFlightInput,
  Flight,
  UpdateFlightInput,
} from "./models";

describe("flight API contracts", () => {
  it("separates response, create, and update payloads", () => {
    expectTypeOf<Flight["status"]>().toEqualTypeOf<string>();

    expectTypeOf<CreateFlightInput>().toEqualTypeOf<{
      airline: string;
      flightNumber: string;
      departureLounge: number;
      arrivalLounge: number;
      departureTime: string;
      arrivalTime: string;
      departureAirportId: number;
      arrivalAirportId: number;
      flightClasses: Flight["flightClasses"];
    }>();

    expectTypeOf<UpdateFlightInput>().toEqualTypeOf<{
      departureLounge: number;
      arrivalLounge: number;
      departureTime: string;
      arrivalTime: string;
      status: number;
      flightClasses: Flight["flightClasses"];
    }>();
  });
});
