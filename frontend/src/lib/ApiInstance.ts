import { API_BASE_URL } from "../data/services/settings";

export class ApiInstance {
  private readonly baseUrl: string;
  private readonly defaultHeaders: Headers;
  private readonly retries: number;

  constructor(
    baseUrl: string,
    defaultHeaders?: HeadersInit,
    retries: number = 3,
  ) {
    this.baseUrl = baseUrl.replace(/\/+$/, "");
    this.defaultHeaders = new Headers(
      defaultHeaders ?? { "Content-Type": "application/json" },
    );
    this.retries = retries;
  }

  private async request<T>(
    endpoint: string,
    options: RequestInit,
    retriesLeft: number,
  ): Promise<T | undefined> {
    const normalizedEndpoint = endpoint.replace(/^\/+/, "");
    const url = `${this.baseUrl}/${normalizedEndpoint}`;
    let response: Response;

    try {
      const headers = new Headers(this.defaultHeaders);
      new Headers(options.headers).forEach((value, key) => headers.set(key, value));

      response = await fetch(url, {
        ...options,
        headers,
      });
    } catch (error) {
      if (retriesLeft > 0) {
        return this.request<T>(endpoint, options, retriesLeft - 1);
      }

      throw error;
    }

    if (!response.ok) {
      const errorText = await response.text();
      const error = new Error(
        `Request failed with status ${response.status}: ${errorText}`,
      );

      if (response.status >= 500 && retriesLeft > 0) {
        return this.request<T>(endpoint, options, retriesLeft - 1);
      }

      throw error;
    }

    if (response.status === 204) {
      return undefined;
    }

    const responseText = await response.text();
    return responseText.trim() ? JSON.parse(responseText) as T : undefined;
  }

  async get<T>(endpoint: string, headers?: HeadersInit): Promise<T | undefined> {
    return this.request<T>(endpoint, { method: "GET", headers }, this.retries);
  }

  async post<T, B>(
    endpoint: string,
    body: B,
    headers?: HeadersInit,
  ): Promise<T | undefined> {
    return this.request<T>(
      endpoint,
      { method: "POST", body: JSON.stringify(body), headers },
      this.retries,
    );
  }

  async put<T, B>(
    endpoint: string,
    body: B,
    headers?: HeadersInit,
  ): Promise<T | undefined> {
    return this.request<T>(
      endpoint,
      { method: "PUT", body: JSON.stringify(body), headers },
      this.retries,
    );
  }

  async delete<T>(
    endpoint: string,
    headers?: HeadersInit,
  ): Promise<T | undefined> {
    return this.request<T>(endpoint, { method: "DELETE", headers }, this.retries);
  }

  async patch<T, B>(
    endpoint: string,
    body: B,
    headers?: HeadersInit,
  ): Promise<T | undefined> {
    return this.request<T>(
      endpoint,
      { method: "PATCH", body: JSON.stringify(body), headers },
      this.retries,
    );
  }
}

export const api = new ApiInstance(API_BASE_URL);
