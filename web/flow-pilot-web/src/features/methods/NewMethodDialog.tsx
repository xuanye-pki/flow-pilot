import { useState } from 'react';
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
import type { NewMethodDraft } from './methodEditorStore';
import { methodTypeLabels } from './methodTypes';

interface NewMethodDialogProps {
  onClose: () => void;
  onCreate: (draft: NewMethodDraft) => void;
}

// Nothing is persisted here; the method is created on its first draft save.
export function NewMethodDialog({ onClose, onCreate }: NewMethodDialogProps) {
  const [methodType, setMethodType] = useState('Scan');
  const [name, setName] = useState('');

  return (
    <Dialog
      open
      fullWidth
      maxWidth="xs"
      aria-labelledby="new-method-title"
      onClose={onClose}
      onSubmit={(event) => {
        event.preventDefault();
        if (name.trim()) onCreate({ methodType, name: name.trim() });
      }}
      slotProps={{ paper: { component: 'form' } }}
    >
      <DialogTitle aria-labelledby="new-method-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <NoteAddOutlinedIcon fontSize="small" color="primary" />
        <span id="new-method-title">新建方法</span>
        <IconButton size="small" aria-label="关闭新建方法" onClick={onClose} sx={{ ml: 'auto' }}>
          <CloseOutlinedIcon fontSize="small" />
        </IconButton>
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={2}>
          <FormControl>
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
          <TextField label="方法名称" name="name" autoFocus required fullWidth
            value={name} onChange={(event) => setName(event.target.value)} slotProps={{ htmlInput: { maxLength: 200 } }} />
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose}>取消</Button>
        <Button variant="contained" type="submit" disabled={!name.trim()}>
          创建并打开编辑器
        </Button>
      </DialogActions>
    </Dialog>
  );
}
