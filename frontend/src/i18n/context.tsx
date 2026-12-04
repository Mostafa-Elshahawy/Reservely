"use client";

import { createContext, useContext } from "react";
import type { ReactNode } from "react";

import type { Dictionary } from ".";

const DictionaryContext = createContext<Dictionary | null>(null);

export const useDictionary = (): Dictionary => {
  const dictionary = useContext(DictionaryContext);

  if (!dictionary) {
    throw new Error("useDictionary must be used within a DictionaryProvider");
  }

  return dictionary;
};

export const DictionaryProvider: React.FC<{
  dictionary: Dictionary;
  children: ReactNode;
}> = ({ dictionary, children }) => (
  <DictionaryContext.Provider value={dictionary}>
    {children}
  </DictionaryContext.Provider>
);

export default DictionaryContext;
