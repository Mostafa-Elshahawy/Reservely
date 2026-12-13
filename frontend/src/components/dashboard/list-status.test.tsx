import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import { DictionaryProvider } from "../../i18n/context";
import dictionary from "../../i18n/dictionaries/en.json";
import { ApiError } from "../../lib/ApiInstance";
import { ListStatus } from "./list-status";

it.each([[401, "Sign in"], [403, "permission"]] as const)(
  "renders a safe message for %i", (status, message) => {
    const markup = renderToStaticMarkup(
      <DictionaryProvider dictionary={dictionary}>
        <ListStatus error={new ApiError(status)} />
      </DictionaryProvider>,
    );
    expect(markup).toContain(message);
    expect(markup).not.toContain("Request failed");
  },
);
