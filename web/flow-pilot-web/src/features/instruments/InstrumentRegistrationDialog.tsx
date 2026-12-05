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
import TextField from '@mui/material/TextField';
import { useId, useState, type FormEvent, type MouseEvent } from 'react';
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
  const titleId = useId();
  const title = instrument ? (instrument.hasConnectionDetails ? '编辑仪器' : '补充登记') : '新增仪器';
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
      setTestError('请输入主机地址和有效的 TCP 端口。');
      return;
    }

    setTesting(true);
    try {
      setVerification(await testConnection({ host, port, deviceSource: source, model: model ?? undefined,
        ...(instrument ? { instrumentId: instrument.instrumentId } : {}) }));
      setParametersChanged(false);
    } catch (err) {
      setTestError(err instanceof Error ? err.message : '测试连接失败。');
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
        <IconButton aria-label="关闭对话框" size="small" disabled={busy} onClick={onClose}>
          <CloseIcon fontSize="small" />
        </IconButton>
      </DialogTitle>
      <DialogContent dividers className="wb-instrument-dialog-body">
        <input type="hidden" name="deviceSource" value={source} />
        <input type="hidden" name="tier" value={instrument ? instrument.tier ?? '' : lambda35Peak.tier} />
        <input type="hidden" name="verificationId" value={verification?.verificationId ?? ''} />
        <div className="wb-instrument-dialog-group">
          <TextField label="仪器型号" name="model" select defaultValue={model ?? ''} disabled={busy}
            slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}>
            <option value={model ?? ''}>{model ?? '型号未登记'}</option>
          </TextField>
        </div>
        <div className="wb-instrument-dialog-group">
          <div className="wb-instrument-dialog-row">
            <span>连接方式</span>
            <ToggleButtonGroup exclusive value="tcp" aria-label="连接方式" size="small" color="primary">
              <ToggleButton value="tcp">TCP/IP</ToggleButton>
              <ToggleButton value="com" disabled>COM</ToggleButton>
            </ToggleButtonGroup>
          </div>
          <div className="wb-instrument-dialog-connection">
            <TextField label="主机地址" name="host" required disabled={busy} onChange={() => invalidateTest()}
              slotProps={{ htmlInput: { maxLength: 253 }, input: { readOnly: current && Boolean(instrument?.host) } }}
              defaultValue={instrument?.host ?? ''} />
            <TextField label="端口" name="port" type="number" required disabled={busy} onChange={() => invalidateTest()}
              slotProps={{ htmlInput: { min: 1, max: 65535 }, input: { readOnly: current && Boolean(instrument?.port) } }}
              defaultValue={instrument?.port ?? ''} />
          </div>
          <TextField label="仪器名称" name="displayName" required disabled={busy}
            slotProps={{ htmlInput: { maxLength: 128 } }} defaultValue={instrument?.displayName ?? ''} />
        </div>
        <div className="wb-instrument-dialog-group">
          <div className="wb-instrument-dialog-columns">
            <TextField label="序列号（自动填写）" value={verification?.serialNumber ?? instrument?.serialNumber ?? ''}
              placeholder="测试连接时自动读取" slotProps={{ input: { readOnly: true }, inputLabel: { shrink: true } }} />
            <TextField label="位置（选填）" name="location" disabled={busy}
              slotProps={{ htmlInput: { maxLength: 128 } }} defaultValue={instrument?.location ?? ''} />
          </div>
          <TextField label="备注（选填）" name="notes" disabled={busy}
            slotProps={{ htmlInput: { maxLength: 512 } }} defaultValue={instrument?.notes ?? ''} />
          <FormControlLabel label="模拟器" control={<Checkbox checked={simulator} disabled={busy || current}
            onChange={(event) => { setSimulator(event.target.checked); invalidateTest(); }} />} />
        </div>
        <Alert severity={verification ? 'success' : testError ? 'error' : parametersChanged ? 'warning' : 'info'} role="status">
          {testing ? '正在测试连接…' : verification ? `验证成功 · ${verification.serialNumber}`
            : testError ?? (activeInstrument ? '请先断开当前仪器，再测试连接。'
              : parametersChanged ? '连接参数已变更，请重新测试。'
              : instrument?.verifiedAtUtc ? '已验证。' : '尚未验证，仍可保存仪器资料。')}
        </Alert>
        {error && <Alert severity="error">{error}</Alert>}
      </DialogContent>
      <DialogActions className="wb-instrument-dialog-actions">
        <Button type="button" variant="outlined" startIcon={<NetworkCheckIcon />} disabled={busy || activeInstrument}
          onClick={(event) => void test(event)}>测试连接</Button>
        <Button variant="outlined" disabled={busy} onClick={onClose}>取消</Button>
        <Button variant="contained" type="submit" disabled={busy}>
          {instrument ? '保存仪器' : '新增仪器'}
        </Button>
      </DialogActions>
    </form>
  </Dialog>;
}
