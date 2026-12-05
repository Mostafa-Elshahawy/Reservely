import type { ComponentType, ReactNode } from "react";

import { DictionaryProvider } from "@/i18n/context";
import type { Locale } from "@/i18n/config";
import { i18n } from "@/i18n/config";
import type { Dictionary } from ".";
import { getDictionary } from ".";

type RouteParams = Record<string, string | string[] | undefined> & {
  lang?: Locale;
};

type SearchParams = Record<string, string | string[] | undefined>;
type DictionaryProps = { dictionary: Dictionary };

interface PageRouteProps {
  params: Promise<RouteParams>;
  searchParams?: Promise<SearchParams>;
}

interface LayoutRouteProps {
  params: Promise<RouteParams>;
  children: ReactNode;
}

export default function withPageDictionary<P extends object>(
  Component: ComponentType<P & DictionaryProps>,
) {
  return async function WithDictionary(props: P & PageRouteProps) {
    const { lang = i18n.defaultLocale } = await props.params;
    const dictionary = await getDictionary(lang);

    return (
      <DictionaryProvider dictionary={dictionary}>
        <Component {...props} dictionary={dictionary} />
      </DictionaryProvider>
    );
  };
}

export function withLayoutDictionary<P extends object>(
  Component: ComponentType<P & DictionaryProps>,
) {
  return async function WithDictionary(props: P & LayoutRouteProps) {
    const { lang = i18n.defaultLocale } = await props.params;
    const dictionary = await getDictionary(lang);

    return (
      <DictionaryProvider dictionary={dictionary}>
        <Component {...props} dictionary={dictionary} />
      </DictionaryProvider>
    );
  };
}
