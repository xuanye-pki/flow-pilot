import type { WavelengthScanMethodDetail } from '../api/methodApi';

export function isControlledMethod(method?: Pick<WavelengthScanMethodDetail, 'lifecycleStatus' | 'methodVersion'> | null) {
  const status = method?.lifecycleStatus ?? 'draft';
  return (method?.methodVersion ?? 1) < 1 || (status !== 'draft' && status !== 'unlocked');
}
