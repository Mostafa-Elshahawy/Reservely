import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";

import englishDictionary from "./dictionaries/en.json";
import { DictionaryProvider, useDictionary } from "./context";

function DictionaryConsumer() {
  const dictionary = useDictionary();

  return <span>{dictionary.sidebar.dashboard}</span>;
}

describe("DictionaryProvider", () => {
  it("rejects useDictionary outside its provider", () => {
    expect(() => renderToStaticMarkup(<DictionaryConsumer />)).toThrow(
      "useDictionary must be used within a DictionaryProvider",
    );
  });

  it("exposes the provided dictionary", () => {
    const markup = renderToStaticMarkup(
      <DictionaryProvider dictionary={englishDictionary}>
        <DictionaryConsumer />
      </DictionaryProvider>,
    );

    expect(markup).toContain("Reservely");
  });
});
