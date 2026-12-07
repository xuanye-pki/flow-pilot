import { useEffect, useMemo, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableContainer from '@mui/material/TableContainer';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { alpha } from '@mui/material/styles';
import MergeTypeOutlinedIcon from '@mui/icons-material/MergeTypeOutlined';
import ShieldOutlinedIcon from '@mui/icons-material/ShieldOutlined';
import { typography } from '../../shared/tokens/designTokens';
import type { Lambda35PeakCapabilities, WavelengthScanMethodDetail } from './methodApi';
import { fieldsFromDetail, type MethodFormFields, type MethodVersionConflict } from './methodEditorStore';

interface ConflictComparisonRow {
  key: string;
  label: string;
  baseValue: string;
  serverValue: string;
  workingValue: string;
  serverChanged: boolean;
  workingChanged: boolean;
  hasDiff: boolean;
  numeric?: boolean;
}

function formatOptionalText(value: string): string {
  const trimmed = value.trim();
  return trimmed ? trimmed : '—';
}

function formatWavelengthValue(raw: string): string {
  const trimmed = raw.trim();
  if (!trimmed) return '—';
  const parsed = Number(trimmed);
  return Number.isFinite(parsed) ? `${parsed} nm` : trimmed;
}

function formatSpeedValue(code: number, capabilities: Lambda35PeakCapabilities): string {
  return capabilities.speeds.find((item) => item.code === code)?.label ?? `速度码 ${code}`;
}

function formatMeasurementMode(mode: string, capabilities: Lambda35PeakCapabilities): string {
  return capabilities.measurementModes.find((item) => item.value === mode)?.label ?? mode;
}

function formatSlitValue(slitNm: number): string {
  return `${slitNm} nm`;
}

function formatLampState(enabled: boolean): string {
  return enabled ? '启用' : '停用';
}

function formatLampSwitchValue(fields: MethodFormFields): string {
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const trimmed = fields.lampSwitchWavelengthInput.trim();
  if (!dualLamp) {
    return trimmed ? `${trimmed} nm（单灯不生效）` : '单灯模式下不生效';
  }
  return trimmed ? `${trimmed} nm` : '未填写';
}

export function buildConflictComparisonRows(
  localBase: WavelengthScanMethodDetail,
  serverDraft: WavelengthScanMethodDetail,
  workingFields: MethodFormFields,
  capabilities: Lambda35PeakCapabilities,
): ConflictComparisonRow[] {
  const baseFields = fieldsFromDetail(localBase);
  const serverFields = fieldsFromDetail(serverDraft);

  const specs: Array<{
    key: string;
    label: string;
    numeric?: boolean;
    format: (fields: MethodFormFields) => string;
  }> = [
    { key: 'name', label: '方法名称', format: (f) => formatOptionalText(f.name) },
    { key: 'description', label: '方法说明', format: (f) => formatOptionalText(f.description) },
    { key: 'startWavelengthNm', label: '起始波长', numeric: true, format: (f) => formatWavelengthValue(f.startWavelengthInput) },
    { key: 'endWavelengthNm', label: '结束波长', numeric: true, format: (f) => formatWavelengthValue(f.endWavelengthInput) },
    { key: 'intervalNm', label: '采点间隔', numeric: true, format: (f) => formatWavelengthValue(f.intervalInput) },
    { key: 'scanSpeedCode', label: '扫描速度', numeric: true, format: (f) => formatSpeedValue(f.scanSpeedCode, capabilities) },
    { key: 'measurementMode', label: '测量模式', format: (f) => formatMeasurementMode(f.measurementMode, capabilities) },
    { key: 'slitBandwidthNm', label: '狭缝带宽', numeric: true, format: (f) => formatSlitValue(f.slitBandwidthNm) },
    { key: 'uvLampEnabled', label: 'UV 灯', format: (f) => formatLampState(f.uvLampEnabled) },
    { key: 'visibleLampEnabled', label: '可见光灯', format: (f) => formatLampState(f.visibleLampEnabled) },
    { key: 'lampSwitchWavelengthNm', label: '灯切换波长', numeric: true, format: formatLampSwitchValue },
  ];

  return specs.map((spec) => {
    const baseValue = spec.format(baseFields);
    const serverValue = spec.format(serverFields);
    const workingValue = spec.format(workingFields);
    const serverChanged = serverValue !== baseValue;
    const workingChanged = workingValue !== baseValue;
    return {
      key: spec.key,
      label: spec.label,
      baseValue,
      serverValue,
      workingValue,
      serverChanged,
      workingChanged,
      hasDiff: serverChanged || workingChanged || serverValue !== workingValue,
      numeric: spec.numeric,
    };
  });
}

export interface MethodVersionConflictDialogProps {
  open: boolean;
  conflict: MethodVersionConflict | null;
  workingFields: MethodFormFields;
  capabilities: Lambda35PeakCapabilities;
  busy: 'save' | 'validate' | 'publish' | 'reload' | 'saveAsNew' | null;
  actionError: string;
  onCancelAndKeep: () => void;
  onConfirmReload: () => void;
  onSaveAsNewDraft: () => void;
  onExited?: () => void;
}

export function MethodVersionConflictDialog({
  open,
  conflict,
  workingFields,
  capabilities,
  busy,
  actionError,
  onCancelAndKeep,
  onConfirmReload,
  onSaveAsNewDraft,
  onExited,
}: MethodVersionConflictDialogProps) {
  const [confirmingReload, setConfirmingReload] = useState(false);

  useEffect(() => {
    if (!open) {
      setConfirmingReload(false);
    }
  }, [open, conflict?.serverDraft.draftVersion]);

  const rows = useMemo(() => {
    if (!conflict) return [];
    return buildConflictComparisonRows(conflict.localBase, conflict.serverDraft, workingFields, capabilities);
  }, [conflict, workingFields, capabilities]);

  const changedCount = rows.filter((row) => row.hasDiff).length;
  const isResolving = busy === 'reload' || busy === 'saveAsNew';

  if (!conflict) {
    return null;
  }

  const { localBase, serverDraft, operation } = conflict;
  const operationLabel = operation === 'publish' ? '发布冲突' : '保存冲突';
  const latestPublished = serverDraft.latestPublishedRevision
    ? `V${serverDraft.latestPublishedRevision.revisionNumber}`
    : '尚未发布';

  return (
    <Dialog
      open={open}
      onClose={() => { if (!isResolving) onCancelAndKeep(); }}
      fullWidth
      maxWidth={false}
      disableRestoreFocus
      aria-labelledby="method-version-conflict-title"
      slotProps={{
        paper: {
          sx: {
            maxWidth: 620,
            border: '1px solid var(--wb-rule-strong)',
          },
        },
        transition: {
          onExited,
        },
      }}
    >
      <DialogTitle
        id="method-version-conflict-title"
        sx={{ display: 'flex', alignItems: 'flex-start', gap: 1.25 }}
      >
        <MergeTypeOutlinedIcon color="error" fontSize="small" sx={{ mt: 0.35 }} />
        <Box>
          <Typography component="span" variant="h2" sx={{ display: 'block' }}>
            {operationLabel}：服务端草稿版本已更新
          </Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
            方法{' '}
            <Box
              component="code"
              sx={{
                ...typography.code,
                px: 0.5,
                py: 0.125,
                bgcolor: 'var(--wb-subtle)',
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
              }}
            >
              {serverDraft.methodCode} · {serverDraft.name}
            </Box>{' '}
            在您编辑期间已被更新至{' '}
            <Box component="strong" sx={{ color: 'text.primary' }}>
              v{serverDraft.draftVersion}
            </Box>
            （本地基准为 v{localBase.draftVersion} · 最新发布 {latestPublished}）。
          </Typography>
        </Box>
      </DialogTitle>

      <DialogContent>
        <Stack spacing={1.5}>
          <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1 }}>
            <Typography variant="caption" color="text.secondary">
              字段级对比（共 {rows.length} 项，其中 {changedCount} 项存在差异）
            </Typography>
            <Stack direction="row" spacing={1}>
              <Chip size="small" variant="outlined" color="warning" label="服务端已更新" />
              <Chip size="small" variant="outlined" color="primary" label="工作副本已修改" />
            </Stack>
          </Box>

          <TableContainer
            sx={{
              maxHeight: 320,
              border: '1px solid var(--wb-rule)',
              borderRadius: '2px',
            }}
          >
            <Table size="small" stickyHeader aria-label="版本冲突字段对比">
              <TableHead>
                <TableRow>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>参数</TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    本地基准 (v{localBase.draftVersion})
                  </TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    服务端最新 (v{serverDraft.draftVersion})
                  </TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    当前工作副本
                  </TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {rows.map((row) => (
                  <TableRow
                    key={row.key}
                    data-changed={row.hasDiff ? 'true' : 'false'}
                    sx={(theme) => ({
                      bgcolor: row.hasDiff ? alpha(theme.palette.action.selected, 0.25) : undefined,
                    })}
                  >
                    <TableCell sx={{ fontWeight: row.hasDiff ? 600 : 400, whiteSpace: 'nowrap' }}>
                      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center' }}>
                        <span>{row.label}</span>
                        {row.hasDiff && (
                          <Chip
                            size="small"
                            variant="outlined"
                            color={row.serverChanged && row.workingChanged ? 'error' : row.serverChanged ? 'warning' : 'primary'}
                            label={row.serverChanged && row.workingChanged ? '双向差异' : row.serverChanged ? '服务端变更' : '本地修改'}
                            sx={{ height: 18, fontSize: '11px' }}
                          />
                        )}
                      </Stack>
                    </TableCell>
                    <TableCell
                      sx={{
                        color: 'text.secondary',
                        ...(row.numeric ? { fontVariantNumeric: 'tabular-nums' } : {}),
                      }}
                    >
                      {row.baseValue}
                    </TableCell>
                    <TableCell
                      sx={(theme) => ({
                        ...(row.numeric ? { fontVariantNumeric: 'tabular-nums' } : {}),
                        ...(row.serverChanged
                          ? {
                              bgcolor: alpha(theme.palette.warning.main, 0.12),
                              borderInlineStart: `2px solid ${theme.palette.warning.main}`,
                              fontWeight: 600,
                            }
                          : {}),
                      })}
                    >
                      {row.serverValue}
                    </TableCell>
                    <TableCell
                      sx={{
                        ...(row.numeric ? { fontVariantNumeric: 'tabular-nums' } : {}),
                        ...(row.workingChanged
                          ? {
                              bgcolor: 'var(--wb-selection)',
                              borderInlineStart: '2px solid var(--wb-accent)',
                              fontWeight: 600,
                            }
                          : {}),
                      }}
                    >
                      {row.workingValue}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>

          <Box
            sx={{
              p: 1.25,
              bgcolor: 'var(--wb-subtle)',
              border: '1px solid var(--wb-rule)',
              borderRadius: '2px',
              display: 'flex',
              alignItems: 'center',
              gap: 1,
            }}
          >
            <ShieldOutlinedIcon color="warning" fontSize="small" />
            <Typography variant="body2" color="text.secondary">
              系统不会静默覆盖服务端 v{serverDraft.draftVersion} 或丢弃您的当前工作副本；请显式选择处置方式。
            </Typography>
          </Box>

          {confirmingReload && (
            <Alert
              severity="warning"
              action={
                <Stack direction="row" spacing={1}>
                  <Button
                    size="small"
                    color="inherit"
                    disabled={isResolving}
                    onClick={() => setConfirmingReload(false)}
                  >
                    返回
                  </Button>
                  <Button
                    size="small"
                    variant="contained"
                    color="warning"
                    disabled={isResolving}
                    onClick={onConfirmReload}
                  >
                    {busy === 'reload' ? '重载中…' : '确认重载服务端版本'}
                  </Button>
                </Stack>
              }
            >
              确认放弃当前工作副本中的未保存修改，并重载服务端草稿版本 v{serverDraft.draftVersion}？
            </Alert>
          )}

          {actionError && <Alert severity="error">{actionError}</Alert>}
        </Stack>
      </DialogContent>

      <DialogActions sx={{ justifyContent: 'space-between', flexWrap: 'wrap', gap: 1 }}>
        <Button
          variant="outlined"
          disabled={isResolving || confirmingReload}
          onClick={() => setConfirmingReload(true)}
        >
          重载服务端版本
        </Button>

        <Stack direction="row" spacing={1}>
          <Button
            variant="outlined"
            disabled={isResolving}
            onClick={onCancelAndKeep}
          >
            取消并保留
          </Button>
          <Button
            variant="contained"
            disabled={isResolving}
            onClick={onSaveAsNewDraft}
          >
            {busy === 'saveAsNew' ? '另存中…' : '另存为新草稿'}
          </Button>
        </Stack>
      </DialogActions>
    </Dialog>
  );
}
