import { useEffect, useRef, useState, type FormEvent } from 'react';
import {
  Alert,
  Box,
  Button,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  IconButton,
  Stack,
  Typography,
} from '@mui/material';
import { ShieldCheck, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { FormInput } from '../../../shared/ui/form';
import type { MethodLifecycleAction } from '../api/methodApi';

export const MAX_ACTOR_NAME_LENGTH = 128;
export const MAX_REASON_LENGTH = 500;

export interface MethodESignRequest {
  action: MethodLifecycleAction;
  actionLabel: string;
  description: string;
  methodName: string;
  methodVersion: number;
}

export interface MethodESignDialogProps {
  request: MethodESignRequest | null;
  busy?: boolean;
  serverError?: string;
  defaultActorName?: string;
  onClose: () => void;
  onConfirm: (payload: { actorName: string; reason: string; requestId: string }) => Promise<boolean> | boolean;
}

export function MethodESignDialog({
  request,
  busy = false,
  serverError = '',
  defaultActorName = '',
  onClose,
  onConfirm,
}: MethodESignDialogProps) {
  const { t } = useTranslation('methods');
  const [actorName, setActorName] = useState(defaultActorName);
  const [reason, setReason] = useState('');
  const [error, setError] = useState('');
  const requestIdRef = useRef<string>('');
  const genRef = useRef(0);

  useEffect(() => {
    genRef.current += 1;
    if (request) {
      requestIdRef.current = crypto.randomUUID();
      setActorName(defaultActorName);
      setReason('');
      setError('');
    }
  }, [request, defaultActorName]);

  const handleDismiss = () => {
    if (busy) return;
    genRef.current += 1;
    setError('');
    onClose();
  };

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (!request || busy) return;

    const trimmedActor = actorName.trim();
    const trimmedReason = reason.trim();
    if (!trimmedActor) {
      setError(t('eSignDialog.actorRequired'));
      return;
    }
    if (trimmedActor.length > MAX_ACTOR_NAME_LENGTH) {
      setError(t('eSignDialog.actorTooLong', { max: MAX_ACTOR_NAME_LENGTH }));
      return;
    }
    if (!trimmedReason) {
      setError(t('eSignDialog.reasonRequired'));
      return;
    }
    if (trimmedReason.length > MAX_REASON_LENGTH) {
      setError(t('eSignDialog.reasonTooLong', { max: MAX_REASON_LENGTH }));
      return;
    }

    const activeGen = genRef.current;
    setError('');
    const ok = await onConfirm({
      actorName: trimmedActor,
      reason: trimmedReason,
      requestId: requestIdRef.current || crypto.randomUUID(),
    });
    if (ok && activeGen === genRef.current) {
      setReason('');
      onClose();
    }
  };

  const visibleError = error || serverError;

  return (
    <Dialog
      open={Boolean(request)}
      onClose={busy ? undefined : handleDismiss}
      maxWidth="xs"
      fullWidth
      aria-labelledby="method-esign-dialog-title"
    >
      <DialogTitle
        id="method-esign-dialog-title"
        sx={{
          py: 1.5,
          px: 2.5,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          borderBottom: '1px solid',
          borderColor: 'divider',
        }}
      >
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
          <ShieldCheck size={17} style={{ color: 'var(--wb-accent)' }} aria-hidden="true" />
          <Typography variant="h6" component="span">
            {t('eSignDialog.title', { actionLabel: request?.actionLabel ?? '' })}
          </Typography>
        </Stack>
        <IconButton onClick={handleDismiss} disabled={busy} aria-label={t('common.close')}>
          <X size={16} />
        </IconButton>
      </DialogTitle>

      <Box component="form" noValidate onSubmit={(e) => void handleSubmit(e)}>
        <DialogContent sx={{ p: 2.5 }}>
          <Box sx={{ display: 'flex', flexDirection: 'column', gap: 'var(--wb-field-gap)' }}>
            <Alert severity="info" role="status" sx={{ py: 0.5, fontSize: 12.5 }}>
              {request?.description}
            </Alert>
            {visibleError && (
              <Alert severity="error" role="alert" sx={{ py: 0.5, fontSize: 12.5 }}>
                {visibleError}
              </Alert>
            )}
            <FormInput
              label={t('eSignDialog.actorLabel')}
              name="actorName"
              required
              disabled={busy}
              maxLength={MAX_ACTOR_NAME_LENGTH}
              autoComplete="username"
              autoCorrect="off"
              autoCapitalize="none"
              spellCheck={false}
              value={actorName}
              onChange={(event) => {
                setActorName(event.target.value);
                if (error) setError('');
              }}
              autoFocus={!defaultActorName}
            />
            <FormInput
              label={t('eSignDialog.reasonLabel')}
              name="reason"
              required
              disabled={busy}
              multiline
              minRows={2}
              maxLength={MAX_REASON_LENGTH}
              meta={`${reason.trim().length}/${MAX_REASON_LENGTH}`}
              value={reason}
              onChange={(event) => {
                setReason(event.target.value);
                if (error) setError('');
              }}
              autoFocus={Boolean(defaultActorName)}
            />
            <Box
              sx={{
                px: 1.25,
                py: 0.75,
                borderRadius: 'var(--wb-radius)',
                border: '1px solid var(--wb-rule)',
                bgcolor: 'var(--wb-subtle)',
              }}
            >
              <Typography variant="caption" color="text.secondary">
                {t('eSignDialog.preSecurityNotice')}
              </Typography>
            </Box>
          </Box>
        </DialogContent>

        <DialogActions
          sx={{
            px: 2.5,
            py: 1.5,
            borderTop: '1px solid var(--wb-rule)',
            bgcolor: 'var(--wb-subtle)',
          }}
        >
          <Button type="button" variant="outlined" color="inherit" disabled={busy} onClick={handleDismiss}>
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="contained" disabled={busy}>
            {busy ? t('eSignDialog.submitting') : t('eSignDialog.confirm')}
          </Button>
        </DialogActions>
      </Box>
    </Dialog>
  );
}
