"use client";

import { authenticatedGet } from "../../lib/authClient";
import type { User } from "../models";

export const getUsers = () => authenticatedGet<User[]>("/users/users");
