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

export function resolveApiBaseUrl(
  internalValue?: string,
  publicValue?: string,
): string {
  return getApiBaseUrl(internalValue?.trim() || publicValue);
}

export const API_BASE_URL = resolveApiBaseUrl(
  process.env.INTERNAL_API_BASE_URL,
  process.env.NEXT_PUBLIC_API_BASE_URL,
);
