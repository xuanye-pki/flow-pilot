import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { useQuery } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import { typography } from '../../shared/tokens/designTokens';
import type { MethodApiClient } from './methodApi';
import { methodTypeLabel } from './methodTypes';

const dateFormat = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

export interface MethodRevisionDocumentProps {
  revisionId: string;
  api: MethodApiClient;
}

export function MethodRevisionDocument({ revisionId, api }: MethodRevisionDocumentProps) {
  const revQuery = useQuery({
    queryKey: ['methods', 'revision', revisionId],
    queryFn: () => api.getRevision(revisionId),
  });
  const capQuery = useQuery({
    queryKey: ['methods', 'capabilities', 'lambda35-peak'],
    queryFn: () => api.getCapabilities(),
  });

  if (revQuery.isPending) {
    return (
      <Box sx={{ p: 'var(--wb-workspace-inset)' }}>
        <Typography role="status" color="text.secondary">
          正在读取只读方法修订…
        </Typography>
      </Box>
    );
  }

  if (revQuery.isError || !revQuery.data) {
    return (
      <Stack spacing={1.5} sx={{ p: 'var(--wb-workspace-inset)', alignItems: 'flex-start' }}>
        <Alert severity="error">
          无法读取方法修订：{revQuery.error instanceof ApiError ? revQuery.error.message : 'Server 不可达。'}
        </Alert>
        <Button variant="outlined" onClick={() => void revQuery.refetch()}>
          重试
        </Button>
      </Stack>
    );
  }

  const revision = revQuery.data;
  const p = revision.parameters;
  const speed = capQuery.data?.speeds.find((s) => s.code === p.scanSpeedCode);
  const speedDisplay = speed ? speed.label : `速度码 ${p.scanSpeedCode}`;
  const modeDisplay = p.measurementMode === 'Absorbance'
    ? '吸光度 (A)'
    : p.measurementMode === 'PercentTransmittance'
      ? '透射率 (%T)'
      : p.measurementMode;

  const rows: Array<{ label: string; value: string; mono?: boolean }> = [
    { label: '起始波长', value: `${p.startWavelengthNm} nm`, mono: true },
    { label: '结束波长', value: `${p.endWavelengthNm} nm`, mono: true },
    { label: '采点间隔', value: `${p.intervalNm} nm`, mono: true },
    { label: '扫描速度', value: speedDisplay, mono: true },
    { label: '测量模式', value: modeDisplay },
    { label: '狭缝带宽', value: `${p.slitBandwidthNm} nm`, mono: true },
    { label: 'UV 灯（氘灯）', value: p.uvLampEnabled ? '启用' : '关闭' },
    { label: '可见光灯（钨灯）', value: p.visibleLampEnabled ? '启用' : '关闭' },
    {
      label: '灯切换波长',
      value: revision.effectiveLampSwitchWavelengthNm !== null && revision.effectiveLampSwitchWavelengthNm !== undefined
        ? `${revision.effectiveLampSwitchWavelengthNm} nm`
        : '未生效（单灯模式）',
      mono: revision.effectiveLampSwitchWavelengthNm !== null && revision.effectiveLampSwitchWavelengthNm !== undefined,
    },
  ];

  return (
    <Box className="wb-workspace">
      <header className="wb-workspace-heading">
        <div>
          <h1>
            {revision.methodName}
            <Chip size="small" label={revision.methodCode} sx={{ ...typography.code }} />
            <Chip size="small" color="primary" variant="outlined" label={`V${revision.revisionNumber}`} />
            <Chip size="small" variant="outlined" label="只读修订" />
          </h1>
          <p>
            {methodTypeLabel(revision.methodType)} · {capQuery.data?.targetModel ?? 'Lambda 35 Peak'}
            <span>·</span>
            发布时间：{dateFormat.format(new Date(revision.publishedAtUtc))}
            <span>·</span>
            预计采点：{revision.expectedPointCount} 点
          </p>
        </div>
      </header>

      <Box sx={{ flex: 1, overflow: 'auto', p: 'var(--wb-workspace-inset)', bgcolor: 'background.paper' }}>
        <Stack spacing={2} sx={{ maxWidth: 720 }}>
          <Alert severity="info">
            此文档为已发布方法修订的冻结只读副本（V{revision.revisionNumber}，来源草稿版本 {revision.draftVersion}）。后续编辑草稿或发布新版本不会更改此处参数。
          </Alert>

          {revision.methodDescription && (
            <Box sx={{ p: 1.5, border: '1px solid var(--wb-rule)', borderRadius: '2px' }}>
              <Typography variant="caption" color="text.secondary">
                方法说明
              </Typography>
              <Typography variant="body1">{revision.methodDescription}</Typography>
            </Box>
          )}

          <Table size="small" aria-label="冻结的 MP 波长扫描参数" sx={{ border: '1px solid var(--wb-rule)' }}>
            <TableBody>
              {rows.map((row) => (
                <TableRow key={row.label}>
                  <TableCell sx={{ width: 220, color: 'text.secondary', fontWeight: 500 }}>
                    {row.label}
                  </TableCell>
                  <TableCell sx={row.mono ? { ...typography.code } : undefined}>
                    {row.value}
                  </TableCell>
                </TableRow>
              ))}
              <TableRow>
                <TableCell sx={{ width: 220, color: 'text.secondary', fontWeight: 500 }}>
                  语义摘要
                </TableCell>
                <TableCell sx={{ ...typography.code, wordBreak: 'break-all' }}>
                  {revision.semanticDigest}
                </TableCell>
              </TableRow>
            </TableBody>
          </Table>
        </Stack>
      </Box>
    </Box>
  );
}
