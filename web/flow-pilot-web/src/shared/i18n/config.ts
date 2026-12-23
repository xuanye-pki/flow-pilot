import { createInstance, type i18n as I18nInstance } from 'i18next';
import { initReactI18next } from 'react-i18next';
import { enUS } from './locales/en-US';

export const SUPPORTED_LOCALES = ['en-US'] as const;
export type AppLocale = (typeof SUPPORTED_LOCALES)[number];

export const DEFAULT_LOCALE: AppLocale = 'en-US';
export const DEFAULT_NS = 'common' as const;
export const I18N_NAMESPACES = ['common', 'instruments', 'measurement', 'methods', 'shell', 'workflows'] as const;
export type I18nNamespace = (typeof I18N_NAMESPACES)[number];

export interface LocaleOption {
  code: AppLocale;
  nativeName: string;
  shortLabel: string;
}

export const LOCALE_OPTIONS: readonly LocaleOption[] = [
  { code: 'en-US', nativeName: 'English', shortLabel: 'EN' },
] as const;

const resources = {
  'en-US': enUS,
} as const;

/**
 * Normalizes a BCP-47 locale tag or stored preference to a supported AppLocale.
 * Falls back to DEFAULT_LOCALE when unsupported or empty.
 */
export function resolveLocale(candidate?: string | null): AppLocale {
  if (!candidate) return DEFAULT_LOCALE;
  const normalized = candidate.trim().replace(/_/g, '-');
  if (!normalized) return DEFAULT_LOCALE;

  const exact = SUPPORTED_LOCALES.find(
    (locale) => locale.toLowerCase() === normalized.toLowerCase(),
  );
  if (exact) return exact;

  const base = normalized.split('-')[0]?.toLowerCase();
  const baseMatch = SUPPORTED_LOCALES.find(
    (locale) => locale.split('-')[0]?.toLowerCase() === base,
  );
  return baseMatch ?? DEFAULT_LOCALE;
}

export function createAppI18n(initialLocale: AppLocale = DEFAULT_LOCALE): I18nInstance {
  const instance = createInstance();
  void instance.use(initReactI18next).init({
    lng: initialLocale,
    fallbackLng: DEFAULT_LOCALE,
    supportedLngs: [...SUPPORTED_LOCALES],
    ns: [...I18N_NAMESPACES],
    defaultNS: DEFAULT_NS,
    fallbackNS: DEFAULT_NS,
    resources,
    initAsync: false,
    returnNull: false,
    returnEmptyString: false,
    interpolation: {
      escapeValue: false,
    },
    react: {
      useSuspense: false,
    },
  });
  return instance;
}

export const i18n = createAppI18n(DEFAULT_LOCALE);

export function getActiveLocale(): AppLocale {
  return resolveLocale(i18n.resolvedLanguage ?? i18n.language);
}

export async function setAppLocale(locale: AppLocale): Promise<AppLocale> {
  const target = resolveLocale(locale);
  if (i18n.language !== target) {
    await i18n.changeLanguage(target);
  }
  if (typeof document !== 'undefined') {
    document.documentElement.lang = target;
  }
  return target;
}
