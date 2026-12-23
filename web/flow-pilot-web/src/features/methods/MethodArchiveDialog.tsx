import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Alert, Button, Dialog, DialogActions, DialogContent, DialogTitle, Stack, Typography } from '@mui/material';
import { useQuery } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { MethodApiClient, WavelengthScanMethodSummary } from './methodApi';

export type ArchiveSessionState = 'clean' | 'dirty' | 'saving' | 'resolve-edit';

interface Props {
  method: WavelengthScanMethodSummary;
  getPreview: NonNullable<MethodApiClient['getMethodArchivePreview']>;
  archive: NonNullable<MethodApiClient['archiveMethod']>;
  checkSession: (id: string) => Promise<ArchiveSessionState>;
  onOpenMethod: () => void;
  onClose: () => void;
  onArchived: () => void;
}

export function MethodArchiveDialog({ method, getPreview, archive, checkSession, onOpenMethod, onClose, onArchived }: Props) {
  const { t } = useTranslation('methods');
  const submitting = useRef(false);
  const [busy, setBusy] = useState(false);
  const [blocked, setBlocked] = useState<Exclude<ArchiveSessionState, 'clean'>>();
  const [error, setError] = useState('');
  const preview = useQuery({
    queryKey: ['method-archive-preview', method.methodId],
    queryFn: async () => {
      const session = await checkSession(method.methodId);
      return session === 'clean' ? { session, data: await getPreview(method.methodId) } : { session };
    },
    retry: false, refetchOnMount: 'always', refetchOnReconnect: false, refetchOnWindowFocus: false,
    staleTime: Infinity, gcTime: 0,
  });
  const session = blocked ?? preview.data?.session;
  const reviewed = preview.data?.data;

  async function confirm() {
    if (submitting.current || !reviewed || session !== 'clean' || preview.isFetching || preview.isError) return;
    submitting.current = true;
    setBusy(true);
    setError('');
    try {
      const current = await checkSession(method.methodId);
      if (current !== 'clean') { setBlocked(current); return; }
      await archive(method.methodId, {
        expectedMethodId: reviewed.methodId, expectedVersion: reviewed.version, expectedReferences: reviewed.references,
      });
      onArchived();
    } catch (failure) {
      setError(failure instanceof ApiError ? failure.message : t('dialogs.archive.archiveFailed'));
      if (failure instanceof ApiError && failure.status === 409) await preview.refetch();
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }

  return (
    <Dialog open fullWidth maxWidth="xs" aria-labelledby="archive-method-title"
      onClose={() => { if (!submitting.current) onClose(); }}
      onSubmit={(event) => { event.preventDefault(); void confirm(); }}
      slotProps={{ paper: { component: 'form' } }}>
      <DialogTitle id="archive-method-title">{t('dialogs.archive.title')}</DialogTitle>
      <DialogContent dividers>
        <Stack spacing={1}>
          <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{reviewed?.name ?? method.name}</Typography>
          {(session === 'dirty' || session === 'saving' || session === 'resolve-edit') && (
            <Alert severity="warning" action={<Button size="small" onClick={onOpenMethod}>{t('dialogs.archive.returnToMethod')}</Button>}>
              {session === 'resolve-edit' ? t('dialogs.archive.resolveEdit')
                : session === 'dirty' ? t('dialogs.archive.dirty') : t('dialogs.archive.saving')}
            </Alert>
          )}
          {preview.isFetching && !reviewed && <Typography variant="body2" role="status">{t('dialogs.archive.checkingRefs')}</Typography>}
          {error && <Alert severity="error">{error}</Alert>}
          {preview.isError && !error && <Alert severity="error" action={<Button size="small" onClick={() => void preview.refetch()}>{t('common.retry')}</Button>}>
            {preview.error instanceof ApiError ? preview.error.message : t('dialogs.archive.failedRefs')}
          </Alert>}
          {reviewed && session === 'clean' && <>
            <Alert severity="warning">{t('dialogs.archive.warning')}</Alert>
            <Typography variant="body2">
              {t('dialogs.archive.refsSummary', {
                published: reviewed.references.publishedWorkflowRevisionIds.length,
                drafts: reviewed.references.drafts.length,
              })}
            </Typography>
            <Typography variant="caption" color="text.secondary">{t('dialogs.archive.refsHint')}</Typography>
          </>}
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button autoFocus disabled={busy} onClick={onClose}>{t('common.cancel')}</Button>
        <Button type="submit" variant="contained" color="error"
          disabled={busy || !reviewed || session !== 'clean' || preview.isFetching || preview.isError}>{t('dialogs.archive.title')}</Button>
      </DialogActions>
    </Dialog>
  );
}
