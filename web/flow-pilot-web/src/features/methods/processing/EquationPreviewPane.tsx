import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Tabs from '@mui/material/Tabs';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { useTheme } from '@mui/material/styles';
import {
  emptyEquationFormula,
  emptyEquationPreviewEntry,
  equationOperandPreviewKey,
  equationPreviewKey,
  EquationPreviewResultView,
  formatEquationNumeric,
  isMissingEquationDiagnostic,
  type EquationPreviewDiagnostic,
  type EquationPreviewEntry,
  type EquationPreviewSnapshot,
} from './EquationFormulaFields';
import {
  evaluateEquationCondition,
  formatEquationDisplayNumber,
  resolveConditionAccent,
  resolveConditionSurface,
  resolveEquationTextColor,
} from './equationFormatting';
import { RecordedSpectrumPreview, type RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import type { ProcessingStep } from './processingChains';

export type EquationPreviewTab = 'current' | 'all' | 'spectrum';

interface EquationPreviewPaneProps {
  steps: ProcessingStep[];
  selectedStep: ProcessingStep;
  selectedFieldError?: string;
  entries: Record<string, EquationPreviewEntry>;
  tab: EquationPreviewTab;
  onTabChange: (tab: EquationPreviewTab) => void;
  spectrumOpen: boolean;
  recordedPreview?: RecordedSpectrumPreviewPorts;
  onSelectStep: (stepId: string) => void;
  onLocateIssue: (stepId: string, issue?: EquationPreviewDiagnostic) => void;
}

function resolveDisplayedPreview(
  step: ProcessingStep,
  entry: EquationPreviewEntry,
): EquationPreviewSnapshot | undefined {
  const formula = step.equation ?? emptyEquationFormula;
  const expectedKey = equationPreviewKey(formula, entry.values);
  return entry.preview?.key === expectedKey ? entry.preview : undefined;
}

function equationDisplayName(step: ProcessingStep): string {
  return step.parameters.variableName?.trim() || step.name?.trim() || '(Unnamed equation)';
}

function summarizeStatus(
  step: ProcessingStep,
  entry: EquationPreviewEntry,
  displayed: EquationPreviewSnapshot | undefined,
  hasFieldError: boolean,
): { label: string; color: string } {
  if (!step.enabled) return { label: 'Disabled', color: 'var(--wb-muted)' };
  if (entry.running) return { label: 'Calculating…', color: 'var(--wb-info)' };
  if (hasFieldError) return { label: 'Error', color: 'var(--wb-danger)' };
  if (displayed?.error) return { label: 'Error', color: 'var(--wb-danger)' };
  const result = displayed?.result;
  if (result) {
    if (result.state === 'Ready') {
      const hasRowError = result.rows?.some((row) => row.diagnostic && !isMissingEquationDiagnostic(row.diagnostic));
      return hasRowError
        ? { label: 'Issue', color: 'var(--wb-danger)' }
        : { label: 'Ready', color: 'var(--wb-success, var(--wb-info))' };
    }
    if (result.state === 'Invalid') {
      return result.diagnostic && isMissingEquationDiagnostic(result.diagnostic)
        ? { label: 'Missing', color: 'var(--wb-muted)' }
        : { label: 'Invalid', color: 'var(--wb-danger)' };
    }
    if (result.state === 'Unsupported') return { label: 'Unsupported', color: 'var(--wb-warning, var(--wb-muted))' };
    return { label: result.state, color: 'var(--wb-muted)' };
  }
  const formulaText = step.equation?.text ?? '';
  if (!formulaText.trim()) return { label: 'No formula', color: 'var(--wb-muted)' };
  return { label: 'Not calculated', color: 'var(--wb-muted)' };
}

function summarizeResult(displayed: EquationPreviewSnapshot | undefined): string {
  if (!displayed) return '—';
  if (displayed.error) return 'Failed';
  const result = displayed.result;
  if (!result) return '—';
  if (result.state !== 'Ready') return result.diagnostic ? 'See diagnostic' : '—';
  if (result.scalar != null) {
    return `${formatEquationNumeric(result.scalar)}${result.unit ? ` ${result.unit}` : ''}`;
  }
  if (result.rows) {
    const missing = result.rows.filter((row) => row.diagnostic && isMissingEquationDiagnostic(row.diagnostic)).length;
    const errors = result.rows.filter((row) => row.diagnostic && !isMissingEquationDiagnostic(row.diagnostic)).length;
    const parts = [`${result.rows.length} rows`];
    if (missing > 0) parts.push(`${missing} missing`);
    if (errors > 0) parts.push(`${errors} error`);
    return parts.join(' · ');
  }
  return '—';
}

export function EquationPreviewPane({
  steps,
  selectedStep,
  selectedFieldError,
  entries,
  tab,
  onTabChange,
  spectrumOpen,
  recordedPreview,
  onSelectStep,
  onLocateIssue,
}: EquationPreviewPaneProps) {
  const theme = useTheme();
  const mode = theme.palette.mode;
  const equationSteps = steps.filter((step) => step.type === 'Equation');
  const effectiveTab: EquationPreviewTab = !recordedPreview && tab === 'spectrum' ? 'current' : tab;
  const currentEntry = entries[selectedStep.id] ?? emptyEquationPreviewEntry;
  const currentFormula = selectedStep.equation ?? emptyEquationFormula;
  const currentDisplayed = !spectrumOpen ? resolveDisplayedPreview(selectedStep, currentEntry) : undefined;
  const currentStatus = summarizeStatus(selectedStep, currentEntry, currentDisplayed, Boolean(selectedFieldError));
  const currentName = equationDisplayName(selectedStep);

  return (
    <Stack spacing={1} sx={{ minWidth: 0 }}>
      <Box sx={{ borderBottom: '1px solid var(--wb-rule)', minWidth: 0 }}>
        <Tabs
          value={effectiveTab}
          aria-label="Equation preview view"
          variant="scrollable"
          scrollButtons={false}
          onChange={(_, next: EquationPreviewTab) => onTabChange(next)}
          sx={{
            minHeight: 28,
            minWidth: 0,
            '& .MuiTab-root': {
              minHeight: 28,
              minWidth: 0,
              py: 0.25,
              px: 0.85,
              fontSize: 12,
              textTransform: 'none',
            },
          }}
        >
          <Tab value="current" label="Current" />
          <Tab value="all" label={`All Results (${equationSteps.length})`} />
          {recordedPreview && <Tab value="spectrum" label="Spectrum" />}
        </Tabs>
      </Box>

      {effectiveTab === 'current' && (
        <Stack spacing={0.75} sx={{ minWidth: 0 }}>
          <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', justifyContent: 'space-between', minWidth: 0 }}>
            <Typography variant="body2" noWrap sx={{ fontWeight: 600, minWidth: 0 }}>
              {currentName}
            </Typography>
            <Typography
              variant="caption"
              sx={{ color: currentStatus.color, fontWeight: 600, flexShrink: 0 }}
            >
              {currentStatus.label}
            </Typography>
          </Stack>

          {!selectedStep.enabled ? (
            <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
              <Typography variant="body2" color="text.secondary">
                {selectedStep.name || currentName} is disabled and excluded from execution.
              </Typography>
            </Paper>
          ) : spectrumOpen ? (
            <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
              <Typography variant="caption" color="text.secondary">
                Temporary CSV spectrum preview is open in Step Parameters.
              </Typography>
            </Paper>
          ) : (
            <>
              {selectedFieldError && (
                <Alert
                  severity="error"
                  action={
                    <Button color="inherit" size="small" onClick={() => onLocateIssue(selectedStep.id)}>
                      Focus formula
                    </Button>
                  }
                >
                  {selectedFieldError}
                </Alert>
              )}

              {currentEntry.running ? (
                <Typography variant="caption" color="text.secondary">Calculating…</Typography>
              ) : currentDisplayed ? (
                <EquationPreviewResultView
                  displayed={currentDisplayed}
                  onLocateIssue={(issue) => onLocateIssue(selectedStep.id, issue)}
                  equationResult={currentFormula.equationResult}
                  condition={currentFormula.condition}
                  variableName={selectedStep.parameters.variableName}
                />
              ) : !currentFormula.text.trim() ? (
                <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
                  <Typography variant="body2" color="text.secondary">
                    No formula entered.
                  </Typography>
                </Paper>
              ) : (
                <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
                  <Typography variant="body2" color="text.secondary">
                    No preview data calculated.
                  </Typography>
                </Paper>
              )}

              {currentFormula.operands.length > 0 && (
                <Box sx={{ overflowX: 'auto', borderTop: '1px solid var(--wb-rule)', pt: 0.75 }}>
                  <Typography variant="caption" sx={{ fontWeight: 600, display: 'block', mb: 0.25 }}>
                    Inputs
                  </Typography>
                  <Table size="small" aria-label="Equation variable drafts" className="tabular-nums">
                    <TableHead>
                      <TableRow>
                        <TableCell sx={{ py: 0.4, px: 0.75 }}>Variable</TableCell>
                        <TableCell sx={{ py: 0.4, px: 0.75 }}>Type</TableCell>
                        <TableCell align="right" sx={{ py: 0.4, px: 0.75 }}>Draft value</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {currentFormula.operands.map((operand, index) => {
                        const raw = currentEntry.values[equationOperandPreviewKey(operand)];
                        const draft = raw?.trim() ? raw.replace(/\r?\n/gu, '; ') : '—';
                        return (
                          <TableRow key={`${operand.name || index}-${index}`}>
                            <TableCell sx={{ py: 0.4, px: 0.75, overflowWrap: 'anywhere' }}>
                              {operand.name || `#${index + 1}`}
                            </TableCell>
                            <TableCell sx={{ py: 0.4, px: 0.75, whiteSpace: 'nowrap' }}>
                              {operand.shape}{operand.unit ? ` · ${operand.unit}` : ''}
                            </TableCell>
                            <TableCell align="right" sx={{ py: 0.4, px: 0.75, maxWidth: 140, overflowWrap: 'anywhere' }}>
                              {draft}
                            </TableCell>
                          </TableRow>
                        );
                      })}
                    </TableBody>
                  </Table>
                </Box>
              )}
            </>
          )}
        </Stack>
      )}

      {effectiveTab === 'all' && (
        <Stack spacing={0.75} sx={{ minWidth: 0 }}>
          <Typography variant="caption" color="text.secondary">
            Individual server previews only. Chain-wide batch equation evaluation is unavailable.
          </Typography>
          {equationSteps.length === 0 ? (
            <Typography variant="body2" color="text.secondary">No equation steps.</Typography>
          ) : (
            <Box sx={{ overflowX: 'auto' }}>
              <Table size="small" aria-label="All equation results" className="tabular-nums">
                <TableHead>
                  <TableRow>
                    <TableCell sx={{ py: 0.45, px: 0.75 }}>Equation</TableCell>
                    <TableCell sx={{ py: 0.45, px: 0.75 }}>Status</TableCell>
                    <TableCell align="right" sx={{ py: 0.45, px: 0.75 }}>Preview</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {equationSteps.map((step) => {
                    const isSelected = step.id === selectedStep.id;
                    const entry = entries[step.id] ?? emptyEquationPreviewEntry;
                    const displayed = resolveDisplayedPreview(step, entry);
                    const status = summarizeStatus(step, entry, displayed, false);
                    const formulaText = step.equation?.text ?? '';
                    const diagnostic = displayed?.result?.diagnostic;
                    const rowError = displayed?.result?.rows?.find((row) =>
                      row.diagnostic && !isMissingEquationDiagnostic(row.diagnostic))?.diagnostic;
                    const issue = (diagnostic && !isMissingEquationDiagnostic(diagnostic) ? diagnostic : undefined) ?? rowError;
                    const name = equationDisplayName(step);
                    const resultConfig = step.equation?.equationResult;
                    const condConfig = step.equation?.condition;
                    const scalar = displayed?.result?.state === 'Ready' ? displayed.result.scalar : null;
                    const formattedScalar = scalar != null
                      ? formatEquationDisplayNumber(scalar, resultConfig?.decimalSetting)
                      : undefined;
                    const condEval = scalar != null && formattedScalar !== undefined
                      ? evaluateEquationCondition(condConfig, formattedScalar, scalar, step.parameters.variableName)
                      : undefined;
                    const summaryText = condEval?.active
                      ? condEval.text
                      : formattedScalar !== undefined
                        ? `${formattedScalar}${resultConfig?.unit?.trim() || displayed?.result?.unit ? ` ${resultConfig?.unit?.trim() || displayed?.result?.unit}` : ''}`
                        : summarizeResult(displayed);
                    const condBg = condEval?.active ? resolveConditionSurface(condEval.fillTone, mode) : '';
                    const condAccent = condEval?.active ? resolveConditionAccent(condEval.fillTone, mode) : '';
                    const valueColor = condAccent || (resultConfig?.color ? resolveEquationTextColor(resultConfig.color, mode) : undefined);
                    return (
                      <TableRow
                        key={step.id}
                        hover
                        selected={isSelected}
                        aria-selected={isSelected}
                        onClick={() => onSelectStep(step.id)}
                        sx={{
                          cursor: 'pointer',
                          bgcolor: condEval?.applyToRow && condBg
                            ? condBg
                            : isSelected ? 'var(--wb-selection)' : undefined,
                          boxShadow: isSelected ? 'inset 2px 0 var(--wb-accent)' : undefined,
                        }}
                      >
                        <TableCell sx={{ py: 0.45, px: 0.75, maxWidth: 150 }}>
                          <Tooltip title={formulaText || 'No formula'} enterDelay={350}>
                            <Typography
                              variant="caption"
                              component="span"
                              noWrap
                              sx={{ display: 'block', fontWeight: isSelected ? 600 : 500 }}
                            >
                              {name}
                            </Typography>
                          </Tooltip>
                        </TableCell>
                        <TableCell sx={{ py: 0.45, px: 0.75, whiteSpace: 'nowrap' }}>
                          <Typography variant="caption" sx={{ color: status.color, fontWeight: 600 }}>
                            {status.label}
                          </Typography>
                        </TableCell>
                        <TableCell align="right" sx={{ py: 0.45, px: 0.75, whiteSpace: 'nowrap' }}>
                          <Stack direction="row" spacing={0.5} sx={{ justifyContent: 'flex-end', alignItems: 'center' }}>
                            <Box
                              component="span"
                              sx={{
                                px: !condEval?.applyToRow && condBg ? 0.5 : 0,
                                borderRadius: '2px',
                                bgcolor: !condEval?.applyToRow ? (condBg || undefined) : undefined,
                                color: valueColor,
                                fontWeight: condEval?.active ? 600 : undefined,
                              }}
                            >
                              {summaryText}
                            </Box>
                            {issue && (
                              <Button
                                size="small"
                                color="error"
                                sx={{ minWidth: 0, px: 0.5, py: 0 }}
                                aria-label={`Locate issue in ${name}`}
                                onClick={(event) => {
                                  event.stopPropagation();
                                  onLocateIssue(step.id, issue);
                                }}
                              >
                                Locate
                              </Button>
                            )}
                          </Stack>
                        </TableCell>
                      </TableRow>
                    );
                  })}
                </TableBody>
              </Table>
            </Box>
          )}
        </Stack>
      )}

      {effectiveTab === 'spectrum' && recordedPreview && (
        <RecordedSpectrumPreview steps={steps} selectedId={selectedStep.id} ports={recordedPreview} />
      )}
    </Stack>
  );
}
