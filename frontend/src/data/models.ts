export interface FlightClass {
  classType: number;
  totalSeats: number;
  availableSeats: number;
  price: number;
}

export interface Flight {
  id: number;
  airline: string;
  flightNumber: string;
  status: string;
  duration: string;
  departureLounge: number;
  arrivalLounge: number;
  departureTime: string;
  arrivalTime: string;
  departureAirport: string;
  arrivalAirport: string;
  departureCity: string;
  departureCountry: string;
  arrivalCity: string;
  arrivalCountry: string;
  flightClasses: FlightClass[];
  createdAt: string;
  updatedAt?: string;
}

export interface PagedResult<T> {
  items: T[];
  totalPages: number;
  totalItemsCount: number;
  itemsFrom: number;
  itemsTo: number;
}

export interface Reservation {
  id: number;
  userId: string;
  numberOfSeats: number;
  reservationDate: string;
  reservationStatus: number;
  airline: string;
  flightNumber: string;
  status: string;
  duration: string;
  departureTime: string;
  arrivalTime: string;
  flightClassType: number;
}

export interface User {
  id: string;
  firstName: string;
  lastName: string;
  fullName: string;
  email: string;
  roles: string[];
}

export interface CreateFlightInput {
  airline: string;
  flightNumber: string;
  departureLounge: number;
  arrivalLounge: number;
  departureTime: string;
  arrivalTime: string;
  departureAirportId: number;
  arrivalAirportId: number;
  flightClasses: FlightClass[];
}

export interface UpdateFlightInput {
  departureLounge: number;
  arrivalLounge: number;
  departureTime: string;
  arrivalTime: string;
  status: number;
  flightClasses: FlightClass[];
}

export interface ReservationInput {
  flightId: number;
  numberOfSeats: number;
  flightClassType: 0 | 1 | 2;
  expectedPrice: number;
}

export interface UserInput {
  firstName: string;
  lastName: string;
  email: string;
  password?: string;
}
