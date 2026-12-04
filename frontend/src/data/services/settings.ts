const DEFAULT_API_BASE_URL = "http://localhost:5185/api";

export function getApiBaseUrl(value?: string): string {
  const candidate = value?.trim() || DEFAULT_API_BASE_URL;

  try {
    new URL(candidate);
  } catch {
    throw new Error("Invalid API base URL");
  }

  return candidate.replace(/\/+$/, "");
}

export const API_BASE_URL = getApiBaseUrl(
  process.env.NEXT_PUBLIC_API_BASE_URL,
);
