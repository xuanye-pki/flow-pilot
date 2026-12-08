import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControl from '@mui/material/FormControl';
import FormControlLabel from '@mui/material/FormControlLabel';
import FormLabel from '@mui/material/FormLabel';
import IconButton from '@mui/material/IconButton';
import Radio from '@mui/material/Radio';
import RadioGroup from '@mui/material/RadioGroup';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import CloseOutlinedIcon from '@mui/icons-material/CloseOutlined';
import NoteAddOutlinedIcon from '@mui/icons-material/NoteAddOutlined';
import { useMutation } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import { MethodCommandError, type MethodApiClient, type WavelengthScanMethodDetail } from './methodApi';
import { methodTypeLabels } from './methodTypes';

interface NewMethodDialogProps {
  api: MethodApiClient;
  onClose: () => void;
  onCreated: (method: WavelengthScanMethodDetail) => void;
}

export function NewMethodDialog({ api, onClose, onCreated }: NewMethodDialogProps) {
  const [methodType, setMethodType] = useState('Scan');
  const [name, setName] = useState('');
  const create = useMutation({
    mutationFn: () => api.create({ methodType, name: name.trim() }),
    onSuccess: onCreated,
  });

  return (
    <Dialog
      open
      fullWidth
      maxWidth="xs"
      aria-labelledby="new-method-title"
      onClose={create.isPending ? undefined : onClose}
      onSubmit={(event) => {
        event.preventDefault();
        if (!create.isPending && name.trim()) create.mutate();
      }}
      slotProps={{ paper: { component: 'form' } }}
    >
      <DialogTitle aria-labelledby="new-method-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <NoteAddOutlinedIcon fontSize="small" color="primary" />
        <span id="new-method-title">新建方法</span>
        <IconButton size="small" aria-label="关闭新建方法" onClick={onClose} disabled={create.isPending} sx={{ ml: 'auto' }}>
          <CloseOutlinedIcon fontSize="small" />
        </IconButton>
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={2}>
          <FormControl disabled={create.isPending}>
            <FormLabel id="new-method-type-label">方法类型</FormLabel>
            <RadioGroup aria-labelledby="new-method-type-label" value={methodType} onChange={(_, value) => setMethodType(value)}
              sx={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 0.5, mt: 0.5 }}>
              {Object.entries(methodTypeLabels).map(([type, label]) => (
                <FormControlLabel key={type} value={type} control={<Radio size="small" />} label={label}
                  sx={{
                    m: 0,
                    pr: 1,
                    border: 1,
                    borderColor: 'divider',
                    borderRadius: 1,
                    gridColumn: type === 'WavelengthProgram' ? '1 / -1' : undefined,
                    ...(methodType === type && { bgcolor: 'action.selected', borderColor: 'primary.main', color: 'primary.main' }),
                  }}
                />
              ))}
            </RadioGroup>
          </FormControl>
          <TextField label="方法名称" name="name" autoFocus required fullWidth disabled={create.isPending}
            value={name} onChange={(event) => setName(event.target.value)} slotProps={{ htmlInput: { maxLength: 200 } }} />
          {create.isError && (
            <Alert severity="error">
              {create.error instanceof ApiError || create.error instanceof MethodCommandError
                ? create.error.message
                : '无法创建方法草稿，请重试。'}
            </Alert>
          )}
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose} disabled={create.isPending}>取消</Button>
        <Button variant="contained" type="submit" disabled={create.isPending || !name.trim()}>
          {create.isPending ? '创建中…' : '创建并打开编辑器'}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
