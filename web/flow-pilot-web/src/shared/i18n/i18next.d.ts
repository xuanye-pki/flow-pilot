import 'i18next';
import type { DEFAULT_NS } from './config';
import type { TranslationResources } from './locales/en-US';

declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: typeof DEFAULT_NS;
    resources: TranslationResources;
    returnNull: false;
  }
}
