import { useRef, useState } from 'react';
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
      setError(failure instanceof ApiError ? failure.message : '归档失败，请重试。');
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
      <DialogTitle id="archive-method-title">归档方法</DialogTitle>
      <DialogContent dividers>
        <Stack spacing={1}>
          <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{reviewed?.name ?? method.name}</Typography>
          {(session === 'dirty' || session === 'saving' || session === 'resolve-edit') && (
            <Alert severity="warning" action={<Button size="small" onClick={onOpenMethod}>返回方法</Button>}>
              {session === 'resolve-edit' ? '方法中有尚未应用的编辑。请返回方法应用或取消后重试。'
                : session === 'dirty' ? '方法有未保存的改动。请先保存或关闭时放弃，再重新归档。' : '方法正在保存或发布，完成后再归档。'}
            </Alert>
          )}
          {preview.isFetching && !reviewed && <Typography variant="body2" role="status">正在核对工作流引用…</Typography>}
          {error && <Alert severity="error">{error}</Alert>}
          {preview.isError && !error && <Alert severity="error" action={<Button size="small" onClick={() => void preview.refetch()}>重试</Button>}>
            {preview.error instanceof ApiError ? preview.error.message : '无法核对工作流引用。'}
          </Alert>}
          {reviewed && session === 'clean' && <>
            <Alert severity="warning">归档后方法将从当前方法库移除，草稿历史和已发布修订保留。</Alert>
            <Typography variant="body2">
              工作流引用：{reviewed.references.publishedWorkflowRevisionIds.length} 个已发布版本，{reviewed.references.drafts.length} 个已保存草稿。
            </Typography>
            <Typography variant="caption" color="text.secondary">已绑定的工作流继续使用原来选定的修订。</Typography>
          </>}
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button autoFocus disabled={busy} onClick={onClose}>取消</Button>
        <Button type="submit" variant="contained" color="error"
          disabled={busy || !reviewed || session !== 'clean' || preview.isFetching || preview.isError}>归档方法</Button>
      </DialogActions>
    </Dialog>
  );
}
