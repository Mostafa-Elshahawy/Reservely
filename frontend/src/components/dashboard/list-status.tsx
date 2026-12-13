import { useDictionary } from "../../i18n/context";
import { ApiError } from "../../lib/ApiInstance";

export function ListStatus({ error }: { error?: unknown }) {
  const { dashboard } = useDictionary();
  if (error === undefined) return <p role="status">{dashboard.loading}</p>;

  const status = error instanceof ApiError ? error.status : undefined;
  const message = status === 401 ? dashboard.signedOut
    : status === 403 ? dashboard.forbidden : dashboard.loadFailed;
  return <p role="alert">{message}</p>;
}
