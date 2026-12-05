import type { Locale } from "@/i18n/config";

export function getNavigationLinks(locale: Locale) {
  const home = `/${locale}`;

  return {
    home,
    destinations: `${home}#destinations`,
    about: `${home}/about-us`,
    contact: `${home}/contact-us`,
  } as const;
}
