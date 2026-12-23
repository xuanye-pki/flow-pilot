import { useLayoutEffect, useRef, useState } from 'react';
import Box from '@mui/material/Box';
import ButtonBase from '@mui/material/ButtonBase';
import Popover from '@mui/material/Popover';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { ChevronDown, Lightbulb, TriangleAlert } from 'lucide-react';
import type { InstrumentTelemetry } from '../features/measurement/recoveryTypes';

export interface PeltierTelemetryView {
  controllerKind: string;
  monitor: 'Block' | 'Probe 1' | 'Probe 2';
  statusDesc?: string | null;
  targetTempC: number | null;
  isBlockOn: boolean;
  blockTempC: number | null;
  isProbe1On: boolean;
  probe1TempC: number | null;
  isProbe2On: boolean;
  probe2TempC: number | null;
  unit?: string;
}

export interface AutoSamplerTelemetryView {
  state?: string | null;
  position: number | null;
  probeDepthMm: number | null;
}

export interface CellChangerTelemetryView {
  position: number | null;
  model?: string | null;
}

export interface SimpleAccessoryStateView {
  state?: string | null;
}

export interface TelemetryAccessoryViews {
  peltier?: PeltierTelemetryView | null;
  autoSampler?: AutoSamplerTelemetryView | null;
  cellChanger?: CellChangerTelemetryView | null;
  stirrer?: SimpleAccessoryStateView | null;
  sipper?: SimpleAccessoryStateView | null;
}

interface AccessorySummaryItem {
  label: string;
  value: string;
  unit?: string;
  status?: string;
  details: [string, string][];
}

function formatReading(value: number | null | undefined, digits = 2): string {
  return value !== null && value !== undefined && Number.isFinite(value) ? value.toFixed(digits) : '—';
}

function hasWarning(item: AccessorySummaryItem): boolean {
  return /error|fault|alarm|warning|failed|disconnected|异常|故障|告警|断开/i.test(item.status ?? '');
}

function buildAccessoryItems(
  telemetry: InstrumentTelemetry | null,
  extra?: TelemetryAccessoryViews,
): AccessorySummaryItem[] {
  const items: AccessorySummaryItem[] = [];
  const peltier = extra?.peltier;
  if (peltier) {
    const channels = {
      Block: peltier.isBlockOn ? peltier.blockTempC : null,
      'Probe 1': peltier.isProbe1On ? peltier.probe1TempC : null,
      'Probe 2': peltier.isProbe2On ? peltier.probe2TempC : null,
    };
    const degrees = (value: number | null) => (value === null ? '—' : `${formatReading(value)} °C`);
    items.push({
      label: '温度',
      value: formatReading(channels[peltier.monitor]),
      unit: peltier.unit ?? '°C',
      status: peltier.statusDesc ?? undefined,
      details: [
        ['温控器', peltier.controllerKind],
        ['监测通道', peltier.monitor],
        ['目标温度', degrees(peltier.targetTempC)],
        ['池槽温度', degrees(channels.Block)],
        ['探头 1', degrees(channels['Probe 1'])],
        ['探头 2', degrees(channels['Probe 2'])],
        ['状态', peltier.statusDesc || '—'],
      ],
    });
  }

  const autoSampler = extra?.autoSampler;
  if (autoSampler) {
    items.push({
      label: '瓶位',
      value: formatReading(autoSampler.position, 0),
      status: autoSampler.state ?? undefined,
      details: [
        ['自动进样器', autoSampler.state || '—'],
        ['瓶位', formatReading(autoSampler.position, 0)],
        ['探针深度', autoSampler.probeDepthMm === null ? '—' : `${formatReading(autoSampler.probeDepthMm)} mm`],
      ],
    });
  }

  const cellChanger = extra?.cellChanger ?? telemetry?.accessories?.cellChanger ?? null;
  if (cellChanger) {
    const position = formatReading(cellChanger.position, 0);
    const details: [string, string][] = [['池位', position]];
    if (cellChanger.model) {
      details.unshift(['池架型号', cellChanger.model]);
    }
    items.push({
      label: '池位',
      value: position,
      details,
    });
  }

  for (const [label, device] of [
    ['搅拌', extra?.stirrer],
    ['进样泵', extra?.sipper],
  ] as const) {
    if (!device) continue;
    const value = device.state || '—';
    items.push({
      label,
      value,
      status: value,
      details: [[label, value]],
    });
  }

  return items.sort((a, b) => Number(hasWarning(b)) - Number(hasWarning(a)));
}

const dividerGroupSx = {
  display: 'inline-flex',
  alignItems: 'center',
  gap: { xs: 1.5, lg: 2.5 },
  '&::before': {
    content: '""',
    width: '1px',
    height: 14,
    bgcolor: 'var(--wb-rule-strong)',
    opacity: 0.55,
    flexShrink: 0,
  },
} as const;

function Readout({
  label,
  value,
  unit,
  primary,
  warning,
  warningLabel,
}: {
  label: string;
  value: string;
  unit?: string;
  primary?: boolean;
  warning?: boolean;
  warningLabel?: string;
}) {
  return (
    <Box
      component="span"
      sx={{
        display: 'inline-flex',
        alignItems: 'baseline',
        gap: 0.75,
        color: warning ? 'var(--wb-warning)' : 'text.secondary',
      }}
    >
      {warning && <TriangleAlert size={13} aria-label={warningLabel} />}
      <span>{label}</span>
      <Box
        component="strong"
        sx={{
          color: warning ? 'inherit' : 'text.primary',
          fontWeight: primary ? 600 : 500,
          fontSize: primary ? 14 : 12,
          maxWidth: primary || unit ? 'none' : 84,
          overflow: 'hidden',
          textOverflow: 'ellipsis',
        }}
      >
        {value}
      </Box>
      {value !== '—' && unit && <span>{unit}</span>}
    </Box>
  );
}

function AccessorySummary({ items, count }: { items: AccessorySummaryItem[]; count: number }) {
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  const hidden = items.length - count;
  const hiddenWarning = items.slice(count).some(hasWarning);
  const detailsLabel = '附件详情';
  const warningLabel = '告警';

  return (
    <>
      <ButtonBase
        className="wb-telemetry-interactive"
        aria-label={detailsLabel}
        aria-expanded={Boolean(anchor)}
        aria-haspopup="dialog"
        onClick={(event) => setAnchor(event.currentTarget)}
        sx={{
          ...dividerGroupSx,
          font: 'inherit',
          py: 0.5,
          pr: 0.5,
          borderRadius: 'var(--wb-radius)',
          minHeight: 24,
          '&:hover': { bgcolor: 'var(--wb-selection)' },
        }}
      >
        {items.slice(0, count).map((item) => (
          <Readout
            key={item.label}
            label={item.label}
            value={item.value}
            unit={item.unit}
            warning={hasWarning(item)}
            warningLabel={warningLabel}
          />
        ))}
        {hidden > 0 && (
          <Box
            component="span"
            sx={{
              display: 'inline-flex',
              alignItems: 'center',
              gap: 0.25,
              color: hiddenWarning ? 'var(--wb-warning)' : 'primary.main',
            }}
          >
            {hiddenWarning && <TriangleAlert size={13} aria-label={warningLabel} />}
            <span>+{hidden}</span>
          </Box>
        )}
        <ChevronDown size={14} aria-hidden="true" />
      </ButtonBase>
      <Popover
        open={Boolean(anchor)}
        anchorEl={anchor}
        onClose={() => setAnchor(null)}
        anchorOrigin={{ vertical: 'bottom', horizontal: 'left' }}
        slotProps={{
          paper: {
            role: 'dialog',
            'aria-label': detailsLabel,
            sx: { width: 280, px: 2 },
          },
        }}
      >
        {items.map((item) => (
          <Stack
            key={item.label}
            spacing={0.5}
            sx={{
              py: 1.5,
              '& + &': { borderTop: '1px solid var(--wb-rule)' },
            }}
          >
            {item.details.map(([label, value]) => (
              <Stack key={label} direction="row" sx={{ justifyContent: 'space-between', gap: 2 }}>
                <Typography variant="body2" color="text.secondary">
                  {label}
                </Typography>
                <Typography
                  variant="body2"
                  sx={{
                    fontVariantNumeric: 'tabular-nums lining-nums',
                    color: hasWarning(item) && value === item.status ? 'var(--wb-warning)' : 'text.primary',
                    overflowWrap: 'anywhere',
                  }}
                >
                  {value}
                </Typography>
              </Stack>
            ))}
          </Stack>
        ))}
      </Popover>
    </>
  );
}

export interface TelemetryReadingsProps {
  telemetry: InstrumentTelemetry | null;
  connected: boolean;
  accessories?: TelemetryAccessoryViews;
}

export function TelemetryReadings({ telemetry, connected, accessories }: TelemetryReadingsProps) {
  const secondaryRef = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(0);

  useLayoutEffect(() => {
    const node = secondaryRef.current;
    if (!node) {
      return;
    }
    const initialWidth = node.getBoundingClientRect().width;
    if (initialWidth > 0) {
      setWidth(initialWidth);
    }
    if (typeof ResizeObserver === 'undefined') {
      return;
    }
    const observer = new ResizeObserver(([entry]) => {
      setWidth(entry.contentRect.width);
    });
    observer.observe(node);
    return () => observer.disconnect();
  }, []);

  const hasTelemetry = connected && telemetry !== null;
  const items = connected ? buildAccessoryItems(telemetry, accessories) : [];
  let remaining = width - (items.length > 0 ? 96 : 0);
  let visibleAccessoryCount = 0;
  for (const item of items) {
    const valueWidth = item.unit ? 84 : Math.min(84, Math.max(32, item.value.length * 9));
    const slot = 64 + valueWidth + (hasWarning(item) ? 18 : 0);
    if (remaining < slot) {
      break;
    }
    remaining -= slot;
    visibleAccessoryCount += 1;
  }

  const showSlit =
    hasTelemetry &&
    telemetry.slitWidthNm !== null &&
    telemetry.slitWidthNm !== undefined &&
    visibleAccessoryCount === items.length &&
    remaining >= 280;

  const lampEntries = hasTelemetry
    ? ([
        ['UV', '紫外灯（氘灯）', telemetry.uvLampOn],
        ['Vis', '可见光灯（钨灯）', telemetry.visibleLampOn],
      ] as ReadonlyArray<readonly [string, string, boolean | null]>).filter(
        (entry): entry is readonly [string, string, boolean] => entry[2] !== null,
      )
    : [];

  const showLamps =
    lampEntries.length > 0 &&
    visibleAccessoryCount === items.length &&
    remaining >= 136;

  return (
    <Stack
      direction="row"
      className="wb-top-telemetry"
      aria-label="仪器状态"
      role="status"
      sx={{
        flex: 1,
        minWidth: 0,
        alignItems: 'center',
        gap: { xs: 1.5, lg: 2.5 },
        whiteSpace: 'nowrap',
        fontSize: 12,
        fontVariantNumeric: 'tabular-nums lining-nums',
        overflow: 'hidden',
      }}
    >
      <Box sx={{ ...dividerGroupSx, flexShrink: 0 }}>
        <Readout
          label="λ"
          value={hasTelemetry ? formatReading(telemetry.wavelengthNm) : '—'}
          unit="nm"
          primary
        />
        <Readout
          label="信号"
          value={hasTelemetry ? formatReading(telemetry.measurementValue, 4) : '—'}
          unit={telemetry?.ordinateUnit ?? 'A'}
          primary
        />
      </Box>

      <Stack
        ref={secondaryRef}
        direction="row"
        sx={{
          flex: 1,
          minWidth: 0,
          alignItems: 'center',
          gap: { xs: 1.5, lg: 2.5 },
          overflow: 'hidden',
        }}
      >
        {items.length > 0 && <AccessorySummary items={items} count={visibleAccessoryCount} />}
        {showSlit && (
          <Box sx={{ ...dividerGroupSx, flexShrink: 0 }}>
            <Readout
              label="狭缝"
              value={formatReading(telemetry.slitWidthNm)}
              unit={telemetry.slitUnit}
            />
          </Box>
        )}
        {showLamps && (
          <Box sx={{ ...dividerGroupSx, color: 'text.secondary', flexShrink: 0 }}>
            <Stack direction="row" sx={{ alignItems: 'center', gap: 1.5 }}>
              <Lightbulb size={14} strokeWidth={1.5} aria-hidden="true" />
              {lampEntries.map(([label, name, on]) => {
                const title = `${name}：${on ? '开启' : '关闭'}`;
                return (
                  <Box
                    key={label}
                    component="span"
                    role="img"
                    aria-label={title}
                    title={title}
                    sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.5 }}
                  >
                    <Box
                      component="span"
                      aria-hidden="true"
                      sx={{
                        width: 5,
                        height: 5,
                        borderRadius: '50%',
                        bgcolor: on ? 'var(--wb-good)' : 'transparent',
                        border: on ? 'none' : '1px solid var(--wb-neutral)',
                      }}
                    />
                    {label}
                  </Box>
                );
              })}
            </Stack>
          </Box>
        )}
      </Stack>
    </Stack>
  );
}
