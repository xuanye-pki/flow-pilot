import { FormTextField } from '../../../shared/ui/form';
import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';


export function StagedMethodFolder({ enabled, name, onEnable, onName, disabled }: {
  enabled: boolean; name: string; disabled?: boolean; onEnable: (value: boolean) => void; onName: (value: string) => void;
}) {
  const { t } = useTranslation('methods');
  return <Box>
    <FormControlLabel control={<Checkbox size="small" checked={enabled} onChange={event => onEnable(event.target.checked)} />}
      label={t('stagedFolder.checkboxLabel')} disabled={disabled} />
    {enabled && <FormTextField label={t('stagedFolder.nameLabel')} value={name} onChange={event => onName(event.target.value)}
      required fullWidth size="small" helperText={t('stagedFolder.helperText')} slotProps={{ htmlInput: { maxLength: 200 } }} />}
  </Box>;
}
