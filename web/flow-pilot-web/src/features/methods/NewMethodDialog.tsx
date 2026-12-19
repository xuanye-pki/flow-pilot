import { useState, type ReactNode } from 'react';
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
import MenuItem from '@mui/material/MenuItem';
import { nativeScanModel, scanModels, type NewMethodDraft } from './methodEditorStore';
import { methodTypeLabels } from './methodTypes';

interface NewMethodDialogProps {
  onClose: () => void;
  onCreate: (draft: NewMethodDraft) => void;
  folderPicker?: ReactNode;
  destinationSummary?: ReactNode;
  destinationReady?: boolean;
}

// Nothing is persisted here; the method is created on its first draft save.
export function NewMethodDialog({ onClose, onCreate, folderPicker, destinationSummary, destinationReady = true }: NewMethodDialogProps) {
  const [methodType, setMethodType] = useState('Scan');
  const [model, setModel] = useState<typeof scanModels[number]>(nativeScanModel);
  const [name, setName] = useState('');

  return (
    <Dialog
      open
      fullWidth
      maxWidth={folderPicker ? 'sm' : 'xs'}
      aria-labelledby="new-method-title"
      onClose={onClose}
      onSubmit={(event) => {
        event.preventDefault();
        if (name.trim() && destinationReady && methodType === 'Scan') {
          onCreate({ methodType, name: name.trim(), ...(model === nativeScanModel ? {} : { instrumentModel: model }) });
        }
      }}
      slotProps={{ paper: { component: 'form', sx: folderPicker ? { height: 'min(580px, calc(100dvh - 48px))' } : undefined } }}
    >
      <DialogTitle aria-labelledby="new-method-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <NoteAddOutlinedIcon fontSize="small" color="primary" />
        <span id="new-method-title">新建方法</span>
        <IconButton size="small" aria-label="关闭新建方法" onClick={onClose} sx={{ ml: 'auto' }}>
          <CloseOutlinedIcon fontSize="small" />
        </IconButton>
      </DialogTitle>
      <DialogContent dividers sx={folderPicker ? { display: 'flex', flexDirection: 'column', gap: 1, overflow: 'hidden' } : undefined}>
        <Stack spacing={2}>
          <FormControl>
            <FormLabel id="new-method-type-label">方法类型</FormLabel>
            <RadioGroup aria-labelledby="new-method-type-label" value={methodType} onChange={(_, value) => setMethodType(value)}
              sx={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 0.5, mt: 0.5 }}>
              {Object.entries(methodTypeLabels).map(([type, label]) => (
                <FormControlLabel key={type} value={type} control={<Radio size="small" />} disabled={type !== 'Scan'} label={label}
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
          <TextField label="目标仪器型号" select fullWidth size="small" value={model}
            onChange={(event) => {
              const selection = scanModels.find((item) => item === event.target.value);
              if (selection) setModel(selection);
            }}>
            {scanModels.map((item) => <MenuItem key={item} value={item}>{item}</MenuItem>)}
          </TextField>
          <TextField label="方法名称" name="name" autoFocus required fullWidth
            value={name} onChange={(event) => setName(event.target.value)} slotProps={{ htmlInput: { maxLength: 200 } }} />
        </Stack>
        {folderPicker}
      </DialogContent>
      <DialogActions>
        {destinationSummary}
        <Button onClick={onClose}>取消</Button>
        <Button variant="contained" type="submit" disabled={!name.trim() || !destinationReady}>
          创建并打开编辑器
        </Button>
      </DialogActions>
    </Dialog>
  );
}
