import { FormField, FormTextField } from '../../shared/ui/form';
import CloseIcon from '@mui/icons-material/Close';
import NetworkCheckIcon from '@mui/icons-material/NetworkCheck';
import PrecisionManufacturingOutlinedIcon from '@mui/icons-material/PrecisionManufacturingOutlined';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControlLabel from '@mui/material/FormControlLabel';
import IconButton from '@mui/material/IconButton';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import { useId, useState, type FormEvent, type MouseEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { InstrumentApiClient, InstrumentConnectionVerification, RegisteredInstrument } from './instrumentApi';
import { lambda35Peak } from './instrumentModels';

interface InstrumentRegistrationDialogProps {
  instrument: RegisteredInstrument | null;
  current: boolean;
  activeInstrument: boolean;
  saving: boolean;
  error: string | null;
  testConnection: InstrumentApiClient['testConnection'];
  onSave: (event: FormEvent<HTMLFormElement>) => void;
  onClose: () => void;
}

export function InstrumentRegistrationDialog({
  instrument, current, activeInstrument, saving, error, testConnection, onSave, onClose,
}: InstrumentRegistrationDialogProps) {
  const { t } = useTranslation('instruments');
  const titleId = useId();
  const title = instrument ? (instrument.hasConnectionDetails ? t('dialog.titleEdit') : t('dialog.titleComplete')) : t('dialog.titleAdd');
  const [simulator, setSimulator] = useState(instrument?.deviceSource === 'simulator');
  const [verification, setVerification] = useState<InstrumentConnectionVerification | null>(null);
  const [testing, setTesting] = useState(false);
  const [testError, setTestError] = useState<string | null>(null);
  const [parametersChanged, setParametersChanged] = useState(false);
  const busy = saving || testing;
  const source = simulator ? 'simulator' : 'physical';
  const model = instrument ? instrument.model : lambda35Peak.model;

  function invalidateTest() {
    if (verification || instrument?.verifiedAtUtc) setParametersChanged(true);
    setVerification(null);
    setTestError(null);
  }

  async function test(event: MouseEvent<HTMLButtonElement>) {
    const form = event.currentTarget.form;
    if (!form) return;
    const fields = new FormData(form);
    const host = String(fields.get('host') ?? '').trim();
    const port = Number(fields.get('port'));
    setVerification(null);
    setTestError(null);
    if (!host || !Number.isInteger(port) || port < 1 || port > 65535) {
      setTestError(t('dialog.testValidationError'));
      return;
    }

    setTesting(true);
    try {
      setVerification(await testConnection({ host, port, deviceSource: source, model: model ?? undefined,
        ...(instrument ? { instrumentId: instrument.instrumentId } : {}) }));
      setParametersChanged(false);
    } catch (err) {
      setTestError(err instanceof Error ? err.message : t('dialog.testFailed'));
    } finally {
      setTesting(false);
    }
  }

  return <Dialog open fullWidth maxWidth={false} aria-labelledby={titleId}
    onClose={busy ? undefined : onClose}
    slotProps={{ paper: { sx: { maxWidth: 560, '--wb-dialog-rule': (theme) => theme.palette.divider } } }}>
    <form className="wb-instrument-dialog-form" onSubmit={(event) => {
      if (busy) {
        event.preventDefault();
        return;
      }
      onSave(event);
    }}>
      <DialogTitle id={titleId} className="wb-instrument-dialog-title">
        <PrecisionManufacturingOutlinedIcon color="primary" fontSize="small" />
        <span>{title}</span>
        <IconButton aria-label={t('dialog.close')} size="small" disabled={busy} onClick={onClose}>
          <CloseIcon fontSize="small" />
        </IconButton>
      </DialogTitle>
      <DialogContent dividers className="wb-instrument-dialog-body">
        <input type="hidden" name="deviceSource" value={source} />
        <input type="hidden" name="tier" value={instrument ? instrument.tier ?? '' : lambda35Peak.tier} />
        <input type="hidden" name="verificationId" value={verification?.verificationId ?? ''} />
        <div className="wb-instrument-dialog-group">
          <FormTextField label={t('dialog.model')} name="model" select defaultValue={model ?? ''} disabled={busy}
            slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}>
            <option value={model ?? ''}>{model ?? t('dialog.unregisteredModel')}</option>
          </FormTextField>
        </div>
        <div className="wb-instrument-dialog-group">
          <FormField label={t('dialog.connectionType')} labelId="instrument-connection-type">
            <ToggleButtonGroup exclusive value="tcp" aria-labelledby="instrument-connection-type" size="small" color="primary">
              <ToggleButton value="tcp">TCP/IP</ToggleButton>
              <ToggleButton value="com" disabled>COM</ToggleButton>
            </ToggleButtonGroup>
          </FormField>
          <div className="wb-instrument-dialog-connection">
            <FormTextField label={t('dialog.host')} name="host" required disabled={busy} onChange={() => invalidateTest()}
              slotProps={{ htmlInput: { maxLength: 253 }, input: { readOnly: current && Boolean(instrument?.host) } }}
              defaultValue={instrument?.host ?? ''} />
            <FormTextField label={t('dialog.port')} name="port" type="number" required disabled={busy} onChange={() => invalidateTest()}
              slotProps={{ htmlInput: { min: 1, max: 65535 }, input: { readOnly: current && Boolean(instrument?.port) } }}
              defaultValue={instrument?.port ?? ''} />
          </div>
          <FormTextField label={t('dialog.displayName')} name="displayName" required disabled={busy}
            slotProps={{ htmlInput: { maxLength: 128 } }} defaultValue={instrument?.displayName ?? ''} />
        </div>
        <div className="wb-instrument-dialog-group">
          <div className="wb-instrument-dialog-columns">
            <FormTextField label={t('dialog.serialAuto')} value={verification?.serialNumber ?? instrument?.serialNumber ?? ''}
              placeholder={t('dialog.serialPlaceholder')} slotProps={{ input: { readOnly: true }, inputLabel: { shrink: true } }} />
            <FormTextField label={t('dialog.location')} name="location" disabled={busy}
              slotProps={{ htmlInput: { maxLength: 128 } }} defaultValue={instrument?.location ?? ''} />
          </div>
          <FormTextField label={t('dialog.notes')} name="notes" disabled={busy}
            slotProps={{ htmlInput: { maxLength: 512 } }} defaultValue={instrument?.notes ?? ''} />
          <FormControlLabel label={t('dialog.simulator')} control={<Checkbox checked={simulator} disabled={busy || current}
            onChange={(event) => { setSimulator(event.target.checked); invalidateTest(); }} />} />
        </div>
        <Alert severity={verification ? 'success' : testError ? 'error' : parametersChanged ? 'warning' : 'info'} role="status">
          {testing ? t('dialog.testing') : verification ? t('dialog.verified', { serial: verification.serialNumber })
            : testError ?? (activeInstrument ? t('dialog.disconnectBeforeTest')
              : parametersChanged ? t('dialog.parametersChanged')
              : instrument?.verifiedAtUtc ? t('dialog.previouslyVerified') : t('dialog.unverifiedHint'))}
        </Alert>
        {error && <Alert severity="error">{error}</Alert>}
      </DialogContent>
      <DialogActions className="wb-instrument-dialog-actions">
        <Button type="button" variant="outlined" startIcon={<NetworkCheckIcon />} disabled={busy || activeInstrument}
          onClick={(event) => void test(event)}>{t('dialog.testAction')}</Button>
        <Button variant="outlined" disabled={busy} onClick={onClose}>{t('dialog.cancel')}</Button>
        <Button variant="contained" type="submit" disabled={busy}>
          {instrument ? t('dialog.submitSave') : t('dialog.submitAdd')}
        </Button>
      </DialogActions>
    </form>
  </Dialog>;
}
