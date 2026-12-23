import common from './common.json';
import instruments from './instruments.json';
import measurement from './measurement.json';
import methods from './methods.json';
import shell from './shell.json';
import workflows from './workflows.json';

export const enUS = {
  common,
  instruments,
  measurement,
  methods,
  shell,
  workflows,
} as const;

export type TranslationResources = typeof enUS;
