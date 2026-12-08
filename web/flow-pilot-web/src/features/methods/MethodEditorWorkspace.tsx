import { useEffect, useRef, useState } from 'react';
import LockOutlinedIcon from '@mui/icons-material/LockOutlined';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Chip from '@mui/material/Chip';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Divider from '@mui/material/Divider';
import FormControlLabel from '@mui/material/FormControlLabel';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { useQueryClient } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { typography } from '../../shared/tokens/designTokens';
import type { WavelengthScanMethodRevisionSummary } from './methodApi';
import { isMethodDirty, type MethodEditorController } from './methodEditorStore';
import { methodsListKey } from './MethodLibraryWorkspace';
import { methodTypeLabel } from './methodTypes';
import { MethodVersionConflictDialog } from './MethodVersionConflictDialog';

type EditorSection = 'general' | 'acquisition' | 'history';

const dateFormat = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

export interface MethodInstrumentReadiness {
  serverReachable: boolean;
  canAcceptNewWork?: boolean;
  linkState?: string;
  canExecuteNewScan?: boolean;
}

export interface MethodEditorWorkspaceProps {
  controller: MethodEditorController;
  instrumentReadiness: MethodInstrumentReadiness;
  visible?: boolean;
  onOpenRevision: (revision: WavelengthScanMethodRevisionSummary) => void;
  onOpenMethod?: (method: { methodId: string; name: string }) => void;
}

export function MethodEditorWorkspace({
  controller,
  instrumentReadiness,
  visible = true,
  onOpenRevision,
  onOpenMethod,
}: MethodEditorWorkspaceProps) {
  const queryClient = useQueryClient();
  const state = useStore(controller.store);
  const [section, setSection] = useState<EditorSection>('general');
  const [confirmPublishOpen, setConfirmPublishOpen] = useState(false);

  const saveButtonRef = useRef<HTMLButtonElement | null>(null);
  const publishButtonRef = useRef<HTMLButtonElement | null>(null);
  const conflictTriggerKindRef = useRef<'save' | 'publish'>('save');
  const pendingFocusKindRef = useRef<'restoreTrigger' | 'afterReload' | null>(null);
  const fieldRefs = useRef<Record<string, HTMLElement | null>>({});
  const setFieldRef = (field: string) => (el: HTMLElement | null) => {
    fieldRefs.current[field] = el;
  };

  useEffect(() => {
    void controller.load();
  }, [controller]);

  if (state.loadState === 'idle' || state.loadState === 'loading') {
    return (
      <Box sx={{ p: 'var(--wb-workspace-inset)' }}>
        <Typography role="status" color="text.secondary">
          正在读取方法草稿…
        </Typography>
      </Box>
    );
  }

  if (state.loadState === 'error' || !state.detail || !state.capabilities) {
    return (
      <Stack spacing={1.5} sx={{ p: 'var(--wb-workspace-inset)', alignItems: 'flex-start' }}>
        <Alert severity="error">{state.loadError || '无法加载方法详情。'}</Alert>
        <Button variant="outlined" onClick={() => void controller.load(true)}>
          重新读取
        </Button>
      </Stack>
    );
  }

  const {
    detail,
    capabilities,
    fields,
    busy,
    actionError,
    actionNotice,
    currentValidation,
    fieldErrors,
    conflict,
    conflictDialogOpen,
    conflictActionError,
  } = state;
  const dirty = isMethodDirty(detail, fields);
  const methodType = methodTypeLabel(detail.methodType);
  const latestPublishedRevNumber = detail.latestPublishedRevision?.revisionNumber ?? null;
  const alreadyPublishedUnchanged = !dirty && !detail.hasUnpublishedChanges && latestPublishedRevNumber !== null;
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const selectedSpeed = capabilities.speeds.find((s) => s.code === fields.scanSpeedCode);
  const nextRevisionNumber = (latestPublishedRevNumber ?? 0) + 1;
  const publishDisabledReason = dirty
    ? '请先保存草稿'
    : alreadyPublishedUnchanged
      ? `当前草稿已发布为 V${latestPublishedRevNumber}`
      : '';

  function focusField(field: string) {
    if (field === 'name' || field === 'description') {
      setSection('general');
    } else {
      setSection('acquisition');
    }
    setTimeout(() => {
      fieldRefs.current[field]?.focus();
    }, 0);
  }

  async function handleSave() {
    conflictTriggerKindRef.current = 'save';
    const ok = await controller.saveDraft();
    if (ok) {
      void queryClient.invalidateQueries({ queryKey: methodsListKey });
    }
  }

  async function handleConfirmPublish() {
    conflictTriggerKindRef.current = 'publish';
    const published = await controller.publish();
    setConfirmPublishOpen(false);
    if (published) {
      void queryClient.invalidateQueries({ queryKey: methodsListKey });
    }
  }

  function handleCancelConflict() {
    pendingFocusKindRef.current = 'restoreTrigger';
    controller.dismissConflictDialog();
  }

  async function handleConfirmReload() {
    pendingFocusKindRef.current = 'afterReload';
    const ok = await controller.reloadFromServer();
    if (!ok) {
      pendingFocusKindRef.current = null;
      return;
    }
    void queryClient.invalidateQueries({ queryKey: methodsListKey });
  }

  async function handleSaveAsNewDraft() {
    pendingFocusKindRef.current = null;
    const created = await controller.saveAsNewDraft();
    if (!created) return;
    await queryClient.invalidateQueries({ queryKey: methodsListKey });
    onOpenMethod?.({ methodId: created.methodId, name: created.name });
  }

  function handleConflictDialogExited() {
    const kind = pendingFocusKindRef.current;
    pendingFocusKindRef.current = null;
    if (kind === 'restoreTrigger') {
      const preferred = conflictTriggerKindRef.current === 'publish'
        ? publishButtonRef.current
        : saveButtonRef.current;
      if (preferred && !preferred.disabled) {
        preferred.focus();
        return;
      }
      if (saveButtonRef.current && !saveButtonRef.current.disabled) {
        saveButtonRef.current.focus();
        return;
      }
      if (publishButtonRef.current && !publishButtonRef.current.disabled) {
        publishButtonRef.current.focus();
        return;
      }
      document.getElementById(`tab-method:${state.methodId}`)?.focus();
    } else if (kind === 'afterReload') {
      if (publishButtonRef.current && !publishButtonRef.current.disabled) {
        publishButtonRef.current.focus();
      }
    }
  }

  const instrumentSummary = !instrumentReadiness.serverReachable
    ? 'Server 待连接'
    : !instrumentReadiness.linkState
      ? '未获取'
      : instrumentReadiness.canExecuteNewScan && instrumentReadiness.canAcceptNewWork
        ? `就绪（${instrumentReadiness.linkState}）`
        : `不可执行新扫描（${instrumentReadiness.linkState}）`;

  return (
    <Box className="wb-workspace">
      <header className="wb-workspace-heading">
        <div>
          <Box component="h1" sx={{ flexWrap: 'wrap', overflowWrap: 'anywhere' }}>
            {detail.name}
            <Chip size="small" label={detail.methodCode} sx={{ ...typography.code }} />
            <Chip size="small" icon={<LockOutlinedIcon />} label={methodType} variant="outlined" />
            {dirty && <Chip size="small" color="warning" variant="outlined" label="未保存更改" />}
          </Box>
          <p>
            {capabilities.targetModel}
            <span>·</span>
            草稿版本 {detail.draftVersion}
            <span>·</span>
            {detail.latestPublishedRevision
              ? `最新已发布 V${detail.latestPublishedRevision.revisionNumber}`
              : '尚未发布正式版本'}
          </p>
        </div>
        <div className="wb-command-bar">
          <Button
            ref={saveButtonRef}
            variant="outlined"
            disabled={busy !== null || !dirty}
            onClick={() => void handleSave()}
          >
            {busy === 'save' ? '保存中…' : '保存草稿'}
          </Button>
          <Button
            variant="outlined"
            disabled={busy !== null}
            onClick={() => void controller.validate()}
          >
            {busy === 'validate' ? '校验中…' : '校验'}
          </Button>
          <Tooltip title={publishDisabledReason}>
            <span>
              <Button
                ref={publishButtonRef}
                variant="contained"
                disabled={busy !== null || dirty || alreadyPublishedUnchanged}
                onClick={() => setConfirmPublishOpen(true)}
              >
                {busy === 'publish' ? '发布中…' : '发布'}
              </Button>
            </span>
          </Tooltip>
          <Button
            variant="outlined"
            onClick={() => setSection('history')}
          >
            版本历史
          </Button>
        </div>
      </header>

      <Box sx={{ flex: 1, display: 'flex', flexDirection: { xs: 'column', sm: 'row' }, minHeight: 0 }}>
        <Box
          component="nav"
          aria-label="方法配置分区"
          sx={{
            width: { xs: 'auto', sm: 184 },
            flex: 'none',
            borderInlineEnd: { sm: '1px solid var(--wb-rule)' },
            borderBottom: { xs: '1px solid var(--wb-rule)', sm: 'none' },
            bgcolor: 'var(--wb-subtle)',
            p: 1,
            display: 'flex',
            flexDirection: { xs: 'row', sm: 'column' },
            flexWrap: 'wrap',
            gap: 0.5,
          }}
        >
          <Typography variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5, display: { xs: 'none', sm: 'block' } }}>
            方法配置
          </Typography>
          <Button
            variant={section === 'general' ? 'outlined' : 'text'}
            aria-current={section === 'general' ? 'true' : undefined}
            color={section === 'general' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('general')}
          >
            常规
          </Button>
          <Button
            variant={section === 'acquisition' ? 'outlined' : 'text'}
            aria-current={section === 'acquisition' ? 'true' : undefined}
            color={section === 'acquisition' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('acquisition')}
          >
            采集
          </Button>
          <Divider sx={{ my: 0.75, display: { xs: 'none', sm: 'block' } }} />
          <Typography variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5, display: { xs: 'none', sm: 'block' } }}>
            修订管理
          </Typography>
          <Button
            variant={section === 'history' ? 'outlined' : 'text'}
            aria-current={section === 'history' ? 'true' : undefined}
            color={section === 'history' ? 'primary' : 'inherit'}
            sx={{ justifyContent: 'flex-start' }}
            onClick={() => setSection('history')}
          >
            版本历史 ({detail.revisions.length})
          </Button>
        </Box>

        <Box sx={{ flex: 1, overflow: 'auto', p: 'var(--wb-workspace-inset)', bgcolor: 'background.paper' }}>
          <Stack spacing={2} sx={{ maxWidth: 720 }}>
            {conflict && !conflictDialogOpen && (
              <Alert
                severity="warning"
                action={
                  <Button color="inherit" size="small" onClick={() => controller.reopenConflictDialog()}>
                    查看冲突详情
                  </Button>
                }
              >
                服务端已存在更新草稿版本（v{conflict.serverDraft.draftVersion}），您的工作副本已保留。
              </Alert>
            )}
            {actionError && <Alert severity="error">{actionError}</Alert>}
            {actionNotice && <Alert severity="success" role="status">{actionNotice}</Alert>}

            {/* Draft validation status (independent of instrument readiness) */}
            {currentValidation === null ? (
              <Alert severity="info">
                参数校验：待校验
              </Alert>
            ) : currentValidation.isValid ? (
              <Alert severity="success">
                参数校验通过 · 预计采点数：{currentValidation.expectedPointCount ?? '—'} 点
                {currentValidation.effectiveLampSwitchWavelengthNm !== null && currentValidation.effectiveLampSwitchWavelengthNm !== undefined
                  ? ` · 有效灯切换波长：${currentValidation.effectiveLampSwitchWavelengthNm} nm`
                  : ' · 单灯模式下切换点未生效'}
              </Alert>
            ) : (
              <Alert severity="error">
                <Stack spacing={0.5}>
                  <Typography variant="body2" sx={{ fontWeight: 600 }}>
                    参数校验未通过（{currentValidation.issues.length} 项需修正）：
                  </Typography>
                  {currentValidation.issues.map((issue, idx) => (
                    <Box key={`${issue.field}-${idx}`}>
                      <Button
                        size="small"
                        color="inherit"
                        sx={{ textAlign: 'left', justifyContent: 'flex-start', p: 0, textDecoration: 'underline' }}
                        onClick={() => focusField(issue.field)}
                      >
                        {issue.message}
                      </Button>
                    </Box>
                  ))}
                </Stack>
              </Alert>
            )}

            {/* Instrument readiness status (explicitly separated) */}
            <Box
              sx={{
                px: 1.5,
                py: 1,
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
                bgcolor: 'var(--wb-subtle)',
              }}
            >
              <Typography variant="body2" color="text.secondary">
                实际设备准备：{instrumentSummary}
              </Typography>
            </Box>

            {section === 'general' && (
              <Stack spacing={2}>
                <Typography variant="h2">常规信息</Typography>
                <TextField
                  label="方法名称"
                  required
                  value={fields.name}
                  onChange={(e) => controller.setField('name', e.target.value)}
                  error={Boolean(fieldErrors.name)}
                  helperText={fieldErrors.name}
                  slotProps={{ htmlInput: { ref: setFieldRef('name') } }}
                />
                <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2}>
                  <TextField
                    label="仪器型号"
                    value={capabilities.targetModel}
                    slotProps={{ input: { readOnly: true } }}
                    sx={{ flex: 1 }}
                  />
                  <TextField
                    label="方法类型"
                    value={methodType}
                    slotProps={{ input: { readOnly: true } }}
                    sx={{ flex: 1 }}
                  />
                </Stack>
                <TextField
                  label="方法说明（可选）"
                  multiline
                  minRows={3}
                  value={fields.description}
                  onChange={(e) => controller.setField('description', e.target.value)}
                  error={Boolean(fieldErrors.description)}
                  helperText={fieldErrors.description}
                  slotProps={{ htmlInput: { ref: setFieldRef('description') } }}
                />
              </Stack>
            )}

            {section === 'acquisition' && (
              <Stack spacing={2.5}>
                <Typography variant="h2">{methodType} · 采集参数</Typography>

                <Stack spacing={1.5}>
                  <Typography variant="h3">波长与采样</Typography>
                  <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2}>
                    <TextField
                      label="起始波长 (nm)"
                      value={fields.startWavelengthInput}
                      onChange={(e) => controller.setField('startWavelengthInput', e.target.value)}
                      error={Boolean(fieldErrors.startWavelengthNm)}
                      helperText={fieldErrors.startWavelengthNm}
                      slotProps={{ htmlInput: { ref: setFieldRef('startWavelengthNm') } }}
                      sx={{ flex: 1 }}
                    />
                    <TextField
                      label="结束波长 (nm)"
                      value={fields.endWavelengthInput}
                      onChange={(e) => controller.setField('endWavelengthInput', e.target.value)}
                      error={Boolean(fieldErrors.endWavelengthNm)}
                      helperText={fieldErrors.endWavelengthNm}
                      slotProps={{ htmlInput: { ref: setFieldRef('endWavelengthNm') } }}
                      sx={{ flex: 1 }}
                    />
                  </Stack>

                  <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2}>
                    <TextField
                      select
                      label="扫描速度 (nm/min)"
                      value={String(fields.scanSpeedCode)}
                      onChange={(e) => controller.setField('scanSpeedCode', Number(e.target.value))}
                      error={Boolean(fieldErrors.scanSpeedCode)}
                      helperText={fieldErrors.scanSpeedCode}
                      slotProps={{ select: { native: true }, htmlInput: { ref: setFieldRef('scanSpeedCode') } }}
                      sx={{ flex: 1 }}
                    >
                      {capabilities.speeds.map((opt) => (
                        <option key={opt.code} value={String(opt.code)}>
                          {opt.label}
                        </option>
                      ))}
                    </TextField>

                    <TextField
                      label="采点间隔 (nm)"
                      value={fields.intervalInput}
                      onChange={(e) => controller.setField('intervalInput', e.target.value)}
                      error={Boolean(fieldErrors.intervalNm)}
                      helperText={
                        fieldErrors.intervalNm
                        ?? (selectedSpeed
                          ? `${selectedSpeed.minIntervalNm}–${selectedSpeed.maxIntervalNm} nm`
                          : undefined)
                      }
                      slotProps={{ htmlInput: { ref: setFieldRef('intervalNm') } }}
                      sx={{ flex: 1 }}
                    />
                  </Stack>
                </Stack>

                <Divider />

                <Stack spacing={1.5}>
                  <Typography variant="h3">光学与量值</Typography>
                  <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2}>
                    <TextField
                      select
                      label="测量模式"
                      value={fields.measurementMode}
                      onChange={(e) => controller.setField('measurementMode', e.target.value)}
                      error={Boolean(fieldErrors.measurementMode)}
                      helperText={fieldErrors.measurementMode}
                      slotProps={{ select: { inputRef: setFieldRef('measurementMode') } }}
                      sx={{ flex: 1 }}
                    >
                      {capabilities.measurementModes.map((mode) => (
                        <MenuItem key={mode.value} value={mode.value} disabled={!mode.enabled}>
                          {mode.enabled ? mode.label : `${mode.label}（暂不可用）`}
                        </MenuItem>
                      ))}
                    </TextField>

                    <TextField
                      select
                      label="狭缝带宽 (nm)"
                      value={String(fields.slitBandwidthNm)}
                      onChange={(e) => controller.setField('slitBandwidthNm', Number(e.target.value))}
                      error={Boolean(fieldErrors.slitBandwidthNm)}
                      helperText={fieldErrors.slitBandwidthNm}
                      slotProps={{ select: { native: true }, htmlInput: { ref: setFieldRef('slitBandwidthNm') } }}
                      sx={{ flex: 1 }}
                    >
                      {capabilities.slits.map((slit) => (
                        <option key={slit.bandwidthNm} value={String(slit.bandwidthNm)}>
                          {slit.label}
                        </option>
                      ))}
                    </TextField>
                  </Stack>
                </Stack>

                <Divider />

                <Stack spacing={1.5}>
                  <Typography variant="h3">光源与灯切换</Typography>
                  <Stack direction="row" spacing={3} sx={{ flexWrap: 'wrap' }}>
                    <FormControlLabel
                      control={
                        <Checkbox
                          checked={fields.uvLampEnabled}
                          onChange={(e) => controller.setField('uvLampEnabled', e.target.checked)}
                          slotProps={{ input: { ref: setFieldRef('uvLampEnabled') } }}
                        />
                      }
                      label="UV 灯（氘灯）"
                    />
                    <FormControlLabel
                      control={
                        <Checkbox
                          checked={fields.visibleLampEnabled}
                          onChange={(e) => controller.setField('visibleLampEnabled', e.target.checked)}
                          slotProps={{ input: { ref: setFieldRef('visibleLampEnabled') } }}
                        />
                      }
                      label="可见光灯（钨灯）"
                    />
                  </Stack>
                  {fieldErrors.uvLampEnabled && (
                    <Typography variant="body2" color="error">
                      {fieldErrors.uvLampEnabled}
                    </Typography>
                  )}

                  <TextField
                    label="灯切换波长 (nm)"
                    value={fields.lampSwitchWavelengthInput}
                    onChange={(e) => controller.setField('lampSwitchWavelengthInput', e.target.value)}
                    disabled={!dualLamp}
                    error={dualLamp && Boolean(fieldErrors.lampSwitchWavelengthNm)}
                    helperText={
                      !dualLamp
                        ? '单灯模式下当前不生效'
                        : fieldErrors.lampSwitchWavelengthNm
                    }
                    slotProps={{ htmlInput: { ref: setFieldRef('lampSwitchWavelengthNm') } }}
                    sx={{ maxWidth: 340 }}
                  />
                </Stack>
              </Stack>
            )}

            {section === 'history' && (
              <Stack spacing={1.5}>
                <Typography variant="h2">版本历史</Typography>

                {detail.revisions.length === 0 ? (
                  <Alert severity="info">
                    暂无已发布修订。
                  </Alert>
                ) : (
                  <Table
                    size="small"
                    aria-label="已发布版本列表"
                    sx={{ border: '1px solid var(--wb-rule)' }}
                  >
                    <TableHead>
                      <TableRow>
                        <TableCell>修订版本</TableCell>
                        <TableCell>来源草稿版本</TableCell>
                        <TableCell>发布时间</TableCell>
                        <TableCell align="right">操作</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {detail.revisions.map((rev) => (
                        <TableRow key={rev.revisionId} hover>
                          <TableCell sx={{ ...typography.code }}>
                            V{rev.revisionNumber}
                          </TableCell>
                          <TableCell sx={{ ...typography.code }}>
                            草稿 {rev.draftVersion}
                          </TableCell>
                          <TableCell>
                            {dateFormat.format(new Date(rev.publishedAtUtc))}
                          </TableCell>
                          <TableCell align="right">
                            <Button
                              size="small"
                              variant="outlined"
                              aria-label={`查看 V${rev.revisionNumber} 只读修订`}
                              onClick={() => onOpenRevision(rev)}
                            >
                              查看只读版本
                            </Button>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
              </Stack>
            )}
          </Stack>
        </Box>
      </Box>

      <Dialog
        open={confirmPublishOpen}
        onClose={() => { if (busy !== 'publish') setConfirmPublishOpen(false); }}
        fullWidth
        maxWidth="sm"
      >
        <DialogTitle>确认发布方法修订</DialogTitle>
        <DialogContent>
          <Stack spacing={1.5}>
            <Box
              sx={{
                p: 1.5,
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
                bgcolor: 'var(--wb-subtle)',
              }}
            >
              <Stack spacing={0.5}>
                <Typography variant="body2">
                  目标方法：{detail.name}（{detail.methodCode}）
                </Typography>
                <Typography variant="body2">
                  拟发布版本：V{nextRevisionNumber}（来源草稿版本 {detail.draftVersion}）
                </Typography>
                <Typography variant="body2" sx={{ ...typography.code }}>
                  波长：{detail.draftParameters.startWavelengthNm} → {detail.draftParameters.endWavelengthNm} nm · 间隔 {detail.draftParameters.intervalNm} nm
                </Typography>
                <Typography variant="body2" sx={{ ...typography.code }}>
                  速度：{selectedSpeed?.label ?? detail.draftParameters.scanSpeedCode} · 狭缝：{detail.draftParameters.slitBandwidthNm} nm · 模式：{capabilities.measurementModes.find((m) => m.value === detail.draftParameters.measurementMode)?.label ?? (detail.draftParameters.measurementMode === 'PercentTransmittance' ? '透射率 (%T)' : detail.draftParameters.measurementMode === 'Absorbance' ? '吸光度 (A)' : detail.draftParameters.measurementMode)}
                </Typography>
                <Typography variant="body2">
                  光源：{detail.draftParameters.uvLampEnabled ? 'UV 开' : 'UV 关'} / {detail.draftParameters.visibleLampEnabled ? '可见光 开' : '可见光 关'}
                  {detail.draftParameters.uvLampEnabled && detail.draftParameters.visibleLampEnabled
                    ? ` · 切换波长 ${detail.draftParameters.lampSwitchWavelengthNm} nm`
                    : ' · 单灯模式下切换点不生效'}
                </Typography>
              </Stack>
            </Box>
            <Typography variant="body2" color="text.secondary">
              已发布修订不可修改。
            </Typography>
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button disabled={busy === 'publish'} onClick={() => setConfirmPublishOpen(false)}>
            取消
          </Button>
          <Button variant="contained" disabled={busy === 'publish'} onClick={() => void handleConfirmPublish()}>
            {busy === 'publish' ? '发布中…' : '确认发布'}
          </Button>
        </DialogActions>
      </Dialog>

      <MethodVersionConflictDialog
        open={visible && conflictDialogOpen}
        conflict={conflict}
        workingFields={fields}
        capabilities={capabilities}
        busy={busy}
        actionError={conflictActionError}
        onCancelAndKeep={handleCancelConflict}
        onConfirmReload={() => void handleConfirmReload()}
        onSaveAsNewDraft={() => void handleSaveAsNewDraft()}
        onExited={handleConflictDialogExited}
      />
    </Box>
  );
}
