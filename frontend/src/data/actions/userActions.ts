"use server";

import { api } from "@/lib/ApiInstance";
import type { User, UserInput } from "@/data/models";

export const getUsers = async () => api.get<User[]>("/users");

export const getUser = async (id: string) => api.get<User>(`/users/${id}`);

export const createUser = async (user: UserInput) =>
  api.post<User, UserInput>("/users", user);

export const updateUser = async (id: string, user: UserInput) =>
  api.put<User, UserInput>(`/users/${id}`, user);

export const deleteUser = async (id: string) => api.delete<void>(`/users/${id}`);
