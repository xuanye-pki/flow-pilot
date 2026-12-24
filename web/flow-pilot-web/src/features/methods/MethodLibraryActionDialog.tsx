import { useState } from 'react';
import { Alert, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel, MenuItem, Stack } from '@mui/material';
import { useTranslation } from 'react-i18next';
import { FormTextField } from '../../shared/ui/form';
import type { ArchiveSessionState } from './MethodArchiveDialog';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodSummary as Method } from './methodApi';

export type LibraryAction = { kind: 'restoreMethod' | 'deleteMethod'; method: Method } | { kind: 'moveMany'; rows: Method[] };

interface Props {
  action: LibraryAction;
  api: MethodApiClient;
  folders: MethodFolder[];
  checkSession?: (id: string) => Promise<ArchiveSessionState>;
  onClose: () => void;
  onDone: () => void;
}

export function MethodLibraryActionDialog({ action, api, folders, checkSession, onClose, onDone }: Props) {
  const { t } = useTranslation('methods');
  const [folder, setFolder] = useState(action.kind === 'restoreMethod' ? action.method.folderId ?? '' : '');
  const [name, setName] = useState(action.kind === 'restoreMethod' ? action.method.name : '');
  const [selected, setSelected] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const label = t(`library.${action.kind}`);
  const deleting = action.kind === 'deleteMethod';
  async function submit() {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      const folderId = folder || null;
      if (action.kind === 'moveMany') {
        const targets = action.rows.filter(m => selected.includes(m.methodId)).map(m => {
          if (m.libraryVersion == null) throw new Error(t('library.commandError'));
          return { methodId: m.methodId, expectedLibraryVersion: m.libraryVersion };
        });
        if (!api.moveMethods || !targets.length) throw new Error(t('library.commandError'));
        await api.moveMethods({ targets, folderId });
      } else {
        const { methodId, libraryVersion } = action.method;
        if (libraryVersion == null) throw new Error(t('library.commandError'));
        if (deleting && api.deleteUnpublished) {
          if (await checkSession?.(methodId) !== 'clean') throw new Error(t('library.finishEdit'));
          await api.deleteUnpublished(methodId, libraryVersion);
        } else if (!deleting && api.restoreMethod) {
          await api.restoreMethod(methodId, { name: name.trim(), folderId, expectedLibraryVersion: libraryVersion });
        } else throw new Error(t('library.commandError'));
      }
      onDone();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t('library.commandError'));
    } finally {
      setBusy(false);
    }
  }
  return <Dialog open fullWidth maxWidth="xs" aria-labelledby="method-action" onClose={busy ? undefined : onClose}>
    <DialogTitle id="method-action">{label}</DialogTitle>
    <DialogContent dividers><Stack spacing={1}>
      {deleting && <Alert severity="warning">{t('library.deleteWarning', { name: action.method.name })}</Alert>}
      {action.kind === 'restoreMethod' && <FormTextField label={t('library.methodNameLabel')} value={name} disabled={busy}
        onChange={e => setName(e.target.value)} />}
      {!deleting && <FormTextField select label={t('library.destinationLabel')} value={folder || 'root'} disabled={busy}
        onChange={e => setFolder(e.target.value === 'root' ? '' : e.target.value)}>
        <MenuItem value="root">{t('library.rootDestination')}</MenuItem>
        {folders.map(f => <MenuItem key={f.folderId} value={f.folderId}>{f.name}</MenuItem>)}
      </FormTextField>}
      {action.kind === 'moveMany' && action.rows.map(m => <FormControlLabel key={m.methodId} label={m.name}
        control={<Checkbox disabled={busy} checked={selected.includes(m.methodId)}
          onChange={(_, checked) => setSelected(ids => checked ? [...ids, m.methodId] : ids.filter(id => id !== m.methodId))} />} />)}
      {error && <Alert severity="error">{error}</Alert>}
    </Stack></DialogContent>
    <DialogActions><Button disabled={busy} onClick={onClose}>{t('common.cancel')}</Button>
      <Button variant="contained" color={deleting ? 'error' : 'primary'} onClick={() => void submit()}
        disabled={busy || (action.kind === 'moveMany' ? !selected.length : !deleting && !name.trim())}>{label}</Button>
    </DialogActions>
  </Dialog>;
}
