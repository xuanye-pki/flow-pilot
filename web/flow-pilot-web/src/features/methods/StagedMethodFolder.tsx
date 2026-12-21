import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import TextField from '@mui/material/TextField';

export function StagedMethodFolder({ enabled, name, onEnable, onName, disabled }: {
  enabled: boolean; name: string; disabled?: boolean; onEnable: (value: boolean) => void; onName: (value: string) => void;
}) {
  return <Box>
    <FormControlLabel control={<Checkbox size="small" checked={enabled} onChange={event => onEnable(event.target.checked)} />}
      label="在所选目录下新建文件夹" disabled={disabled} />
    {enabled && <TextField label="新文件夹名称" value={name} onChange={event => onName(event.target.value)}
      required fullWidth size="small" helperText="只在新方法保存成功时创建。" slotProps={{ htmlInput: { maxLength: 200 } }} />}
  </Box>;
}
