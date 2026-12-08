import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableContainer from '@mui/material/TableContainer';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import AddOutlinedIcon from '@mui/icons-material/AddOutlined';
import SearchOutlinedIcon from '@mui/icons-material/SearchOutlined';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import { typography } from '../../shared/tokens/designTokens';
import type { MethodApiClient, WavelengthScanMethodSummary } from './methodApi';

export const methodsListKey = ['methods', 'list'] as const;

const acquisitionTypeLabels: Record<string, string> = {
  MpWavelengthScan: 'MP 波长扫描',
};

function draftStatusSummary(row: WavelengthScanMethodSummary): {
  label: string;
  color: 'default' | 'success' | 'warning';
} {
  if (row.latestPublishedRevisionNumber === null || row.latestPublishedRevisionNumber === undefined) {
    return { label: '未发布', color: 'default' };
  }
  if (row.hasUnpublishedChanges) {
    return { label: '草稿已修改', color: 'warning' };
  }
  return { label: '已发布', color: 'success' };
}

export interface MethodLibraryWorkspaceProps {
  api: MethodApiClient;
  dense?: boolean;
  onOpenMethod: (method: { methodId: string; name: string }) => void;
}

export function MethodLibraryWorkspace({ api, dense = false, onOpenMethod }: MethodLibraryWorkspaceProps) {
  const queryClient = useQueryClient();
  const [searchText, setSearchText] = useState('');
  const [createError, setCreateError] = useState('');

  const trimmedQuery = searchText.trim();
  const listQuery = useQuery({
    queryKey: [...methodsListKey, trimmedQuery],
    queryFn: () => api.list(trimmedQuery || undefined),
    staleTime: 0,
  });

  const createMethod = useMutation({
    mutationFn: () => api.create({}),
    onMutate: () => setCreateError(''),
    onSuccess: (created) => {
      void queryClient.invalidateQueries({ queryKey: methodsListKey });
      onOpenMethod({ methodId: created.methodId, name: created.name });
    },
    onError: (error) => {
      setCreateError(error instanceof ApiError ? error.message : '无法创建波长扫描方法草稿，请重试。');
    },
  });

  const rows = listQuery.data ?? [];
  const hasSearch = trimmedQuery.length > 0;

  return (
    <Box className="wb-workspace">
      <header className="wb-workspace-heading">
        <div>
          <h1>方法库</h1>
          <p>
            管理与发布波长扫描方法草稿
            <span>·</span>
            支持按名称或方法标识检索
          </p>
        </div>
        <div className="wb-command-bar">
          <Button
            variant="contained"
            startIcon={<AddOutlinedIcon />}
            disabled={createMethod.isPending}
            onClick={() => createMethod.mutate()}
          >
            新建方法
          </Button>
          <Button
            variant="outlined"
            disabled={listQuery.isFetching}
            onClick={() => void listQuery.refetch()}
          >
            刷新
          </Button>
        </div>
      </header>

      <Box
        sx={{
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          flexWrap: 'wrap',
          gap: 'var(--wb-space-sm)',
          px: 'var(--wb-inset)',
          py: 'var(--wb-space-sm)',
          bgcolor: 'background.paper',
          borderBottom: '1px solid var(--wb-rule)',
        }}
      >
        <TextField
          label="搜索方法"
          placeholder="按名称或标识（如 M-001）搜索…"
          value={searchText}
          onChange={(e) => setSearchText(e.target.value)}
          sx={{ minWidth: 280 }}
          slotProps={{
            input: {
              startAdornment: <SearchOutlinedIcon fontSize="small" sx={{ mr: 0.75, color: 'text.secondary' }} />,
            },
          }}
        />
        <Typography variant="body2" color="text.secondary" sx={{ fontVariantNumeric: 'tabular-nums' }}>
          {listQuery.isSuccess ? `共 ${rows.length} 个方法` : ''}
        </Typography>
      </Box>

      <Box sx={{ flex: 1, p: 'var(--wb-workspace-inset)', overflow: 'auto' }}>
        <Stack spacing={1.5}>
          {createError && <Alert severity="error">{createError}</Alert>}

          {listQuery.isPending && (
            <Typography role="status" color="text.secondary">
              正在加载方法库…
            </Typography>
          )}

          {listQuery.isError && (
            <Alert
              severity="error"
              action={
                <Button color="inherit" size="small" onClick={() => void listQuery.refetch()}>
                  重试
                </Button>
              }
            >
              加载方法库失败：{listQuery.error instanceof ApiError ? listQuery.error.message : '无法连接 Server。'}
            </Alert>
          )}

          {listQuery.isSuccess && rows.length === 0 && !hasSearch && (
            <Alert severity="info">
              方法库暂无方法。点击“新建方法”创建 MP 波长扫描草稿。
            </Alert>
          )}

          {listQuery.isSuccess && rows.length === 0 && hasSearch && (
            <Alert
              severity="info"
              action={
                <Button color="inherit" size="small" onClick={() => setSearchText('')}>
                  清除搜索
                </Button>
              }
            >
              未找到匹配的方法（检索词：{trimmedQuery}）。请尝试调整搜索词或清除筛选。
            </Alert>
          )}

          {listQuery.isSuccess && rows.length > 0 && (
            <TableContainer
              sx={{
                bgcolor: 'background.paper',
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
              }}
            >
              <Table size={dense ? 'small' : 'medium'} aria-label="方法库列表">
                <TableHead>
                  <TableRow>
                    <TableCell>方法名称</TableCell>
                    <TableCell>采集类型</TableCell>
                    <TableCell>最新发布版本</TableCell>
                    <TableCell>草稿状态</TableCell>
                    <TableCell align="right">操作</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {rows.map((row) => {
                    const status = draftStatusSummary(row);
                    return (
                      <TableRow key={row.methodId} hover>
                        <TableCell>
                          <Stack spacing={0.25}>
                            <Typography variant="body1" sx={{ fontWeight: 500 }}>
                              {row.name}
                            </Typography>
                            <Typography variant="body2" color="text.secondary">
                              <Box component="span" sx={{ ...typography.code }}>
                                {row.methodCode}
                              </Box>
                              {row.description ? ` · ${row.description}` : ''}
                            </Typography>
                          </Stack>
                        </TableCell>
                        <TableCell>
                          {acquisitionTypeLabels[row.acquisitionType] ?? row.acquisitionType}
                        </TableCell>
                        <TableCell sx={{ ...typography.code }}>
                          {row.latestPublishedRevisionNumber !== null && row.latestPublishedRevisionNumber !== undefined
                            ? `V${row.latestPublishedRevisionNumber}`
                            : '—'}
                        </TableCell>
                        <TableCell>
                          <Chip
                            size="small"
                            variant="outlined"
                            color={status.color}
                            label={status.label}
                          />
                        </TableCell>
                        <TableCell align="right">
                          <Button
                            size="small"
                            variant="outlined"
                            aria-label={`打开 ${row.name}`}
                            onClick={() => onOpenMethod({ methodId: row.methodId, name: row.name })}
                          >
                            打开
                          </Button>
                        </TableCell>
                      </TableRow>
                    );
                  })}
                </TableBody>
              </Table>
            </TableContainer>
          )}
        </Stack>
      </Box>
    </Box>
  );
}
