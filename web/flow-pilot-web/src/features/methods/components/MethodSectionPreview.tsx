import { Box, Stack, Typography } from '@mui/material';
import { useTranslation } from 'react-i18next';
import { typography } from '../../../shared/tokens/designTokens';
import { calibrationFields, type CalibrationPreview } from '../domain/calibrationDraft';
import { activeRateFields } from '../domain/timeDriveDraft';
import { readThermalDraft, thermalCurve } from '../domain/thermalRamp';
import type { FluidicsCapability } from '../domain/methodFluidics';
import type { TemperatureCapability } from '../domain/methodTemperature';
import { accessoryDisplayName, accessorySummary, type AccessoryPane } from './MethodAccessoriesWorkspace';
import {
  defaultOutputOptions,
  formatOutputNumber,
  isEnergyMode,
  type EditableMethodDetail,
  type MethodFormFields,
} from '../store/methodEditorStore';
import { methodTypeLabel } from '../domain/methodTypes';

export interface MethodSectionPreviewProps {
  section: string;
  detail: EditableMethodDetail;
  fields: MethodFormFields;
  issueCount?: number;
  availableAccessories?: AccessoryPane[];
  temperature?: TemperatureCapability | null;
  fluidicCapability?: FluidicsCapability | null;
  calibrationPreview?: CalibrationPreview | null;
  analyteName?: string;
}

const OUTPUT_SAMPLE_VALUES = [0.000123456, 0.987654, 123.456789, 123456.789] as const;

function ordinateDisplayLabel(mode: string): string {
  switch (mode) {
    case 'PercentTransmittance': return 'Transmittance';
    case 'PercentReflectance': return 'Reflectance';
    default: return mode;
  }
}

function Summary({
  title,
  rows,
  numericLabels,
}: {
  title: string;
  numericLabels?: boolean;
  rows: Array<[string, string | number]>;
}) {
  return (
    <Stack spacing={1.5}>
      <Typography variant="h3">{title}</Typography>
      <Box component="dl" className="tabular-nums" sx={{ m: 0, containerType: 'inline-size' }}>
        {rows.map(([label, value]) => (
          <Box
            key={label}
            sx={{
              display: 'grid',
              gridTemplateColumns: 'minmax(0, 1fr)',
              '@container (min-width: 228px)': { gridTemplateColumns: 'minmax(0, 1fr) minmax(0, 1.2fr)' },
              gap: 1,
              py: 1,
              borderBottom: '1px solid var(--wb-rule)',
              overflowWrap: 'anywhere',
            }}
          >
            <Typography component="dt" color="text.secondary" sx={{ textAlign: numericLabels ? 'right' : 'left' }}>
              {label}
            </Typography>
            <Typography
              component="dd"
              sx={{ m: 0, textAlign: 'right', fontWeight: typography.panelHeading.fontWeight }}
            >
              {value}
            </Typography>
          </Box>
        ))}
      </Box>
    </Stack>
  );
}

export function MethodSectionPreview({
  section,
  detail,
  fields,
  issueCount = 0,
  availableAccessories = [],
  temperature,
  fluidicCapability,
  calibrationPreview,
  analyteName,
}: MethodSectionPreviewProps) {
  const { t } = useTranslation('methods');
  const { t: tCommon } = useTranslation('common');

  switch (section) {
    case 'general': {
      const status = detail.lifecycleStatus ?? 'draft';
      return (
        <Summary
          title={t('sectionPreview.general.title')}
          rows={[
            [t('sectionPreview.general.model'), detail.configuration.instrumentModel],
            [t('sectionPreview.general.type'), methodTypeLabel(detail.methodType ?? detail.configuration.methodType)],
            [t('sectionPreview.general.status'), tCommon(`methodStatus.${status}`, { defaultValue: status })],
            [t('sectionPreview.general.version'), `v${detail.methodVersion ?? 1}`],
            [t('sectionPreview.general.draft'), detail.methodId ? `r${detail.draftVersion}` : '—'],
            [
              t('sectionPreview.general.published'),
              detail.latestPublishedRevision ? `V${detail.latestPublishedRevision.revisionNumber}` : t('library.unpublished'),
            ],
          ]}
        />
      );
    }
    case 'samples': {
      const rows = fields.sampleTemplate?.rows ?? [];
      return (
        <Summary
          title={t('sectionPreview.sequence.title')}
          rows={[
            [t('sectionPreview.sequence.totalRows'), rows.length],
            ...(['Sample', 'Standard', 'Control', 'Blank'] as const).map((type): [string, number] => [
              t('sectionPreview.sequence.typeRows', { type }),
              rows.filter((row) => row.type === type).length,
            ]),
            [t('sectionPreview.sequence.excluded'), 0],
          ]}
        />
      );
    }
    case 'accessories': {
      const items = availableAccessories.length
        ? availableAccessories
        : (['cellChanger', 'autoSampler', 'peltier', 'sipper', 'stirrer'] as AccessoryPane[]);
      return (
        <Summary
          title={detail.configuration.instrumentModel}
          rows={items.map((item) => [
            accessoryDisplayName(item, t),
            accessorySummary(item, fields.accessories, {
              temperature,
              fluidicCapability,
              offLabel: t('accessories.off'),
            }),
          ])}
        />
      );
    }
    case 'corrections': {
      const energy = isEnergyMode(fields.measurementMode);
      const bc = fields.baselineCorrection;
      const expireTime = bc?.expireTime;
      const invalidExpire = fields.baselineExpirationDraft !== undefined || (expireTime != null && (!Number.isSafeInteger(expireTime) || expireTime < 1));
      const unitLabel = bc && expireTime === 1 ? bc.expireUnit.slice(0, -1) : bc?.expireUnit;
      const expiration = energy
        ? '—'
        : bc?.neverExpire
          ? t('sectionPreview.corrections.never')
          : invalidExpire
            ? t('sectionPreview.corrections.checkValue')
            : bc && expireTime != null
              ? `${expireTime} ${unitLabel}`
              : '—';
      return (
        <Summary
          title={t('sectionPreview.corrections.title')}
          rows={[
            [t('sectionPreview.corrections.ordinate'), ordinateDisplayLabel(fields.measurementMode)],
            [
              t('sectionPreview.corrections.baseline100'),
              !energy && fields.use100Baseline ? t('sectionPreview.corrections.on') : t('sectionPreview.corrections.off'),
            ],
            [
              t('sectionPreview.corrections.baseline0'),
              !energy && fields.use0Baseline ? t('sectionPreview.corrections.on') : t('sectionPreview.corrections.off'),
            ],
            [t('sectionPreview.corrections.expiration'), expiration],
          ]}
        />
      );
    }
    case 'calibration': {
      const standards = fields.sampleTemplate?.rows.filter((row) => row.type === 'Standard') ?? [];
      const points = calibrationPreview?.points ?? [];
      const distinctLevels = new Set(points.map((point) => point.concentration)).size;
      const cal = fields.calibration ?? calibrationFields();
      const r2Min = !cal?.checkR2
        ? t('sectionPreview.calibration.off')
        : cal.r2Limit.trim() && Number.isFinite(Number(cal.r2Limit))
          ? cal.r2Limit
          : t('sectionPreview.calibration.checkLimit');
      return (
        <Summary
          title={t('sectionPreview.calibration.title')}
          rows={[
            [t('sectionPreview.calibration.analyte'), analyteName?.trim() || '—'],
            [t('sectionPreview.calibration.usablePoints'), `${points.length} / ${standards.length}`],
            [t('sectionPreview.calibration.distinctLevels'), distinctLevels],
            [t('sectionPreview.calibration.r2'), calibrationPreview?.rSquared?.toFixed(6) ?? '—'],
            [t('sectionPreview.calibration.r2Min'), r2Min],
          ]}
        />
      );
    }
    case 'rate': {
      const td = fields.timeDrive;
      if (!td) return null;
      const active = activeRateFields(td);
      const windowValue = active.slope
        ? `${td.values['rate.startSeconds']}–${td.values['rate.endSeconds']} s`
        : active.endpoint
          ? active.manual
            ? `${td.values['rate.endpointSeconds']} s`
            : td.endpointMode ?? 'Automatic'
          : '—';
      const baselineValue = active.baseline
        ? `${td.values['rate.baselineStartSeconds']}–${td.values['rate.baselineEndSeconds']} s`
        : t('sectionPreview.rate.off');
      return (
        <Summary
          title={t('sectionPreview.rate.title')}
          rows={[
            [t('sectionPreview.rate.duration'), `${td.values.durationSeconds} s`],
            [t('sectionPreview.rate.interval'), `${td.values.intervalSeconds} s`],
            [t('sectionPreview.rate.analysis'), td.rateMode ?? 'None'],
            [t('sectionPreview.rate.window'), windowValue],
            [t('sectionPreview.rate.baseline'), baselineValue],
          ]}
        />
      );
    }
    case 'ramp': {
      const rows = fields.thermalRows ?? [];
      const draft = readThermalDraft(rows);
      const line = draft.issues.length ? [] : thermalCurve(draft.stages);
      const totalCycles = draft.issues.length
        ? '—'
        : draft.stages.reduce((sum, stage) => sum + stage.cycles, 0);
      return (
        <Summary
          title={t('sectionPreview.ramp.title')}
          rows={[
            [t('sectionPreview.ramp.stages'), rows.length],
            [t('sectionPreview.ramp.totalCycles'), totalCycles],
            [t('sectionPreview.ramp.start'), rows[0]?.startTemperatureC ? `${rows[0].startTemperatureC} °C` : '—'],
            [t('sectionPreview.ramp.end'), rows.at(-1)?.targetTemperatureC ? `${rows.at(-1)!.targetTemperatureC} °C` : '—'],
            [t('sectionPreview.ramp.duration'), line.length ? `${(line.at(-1)![0] / 60).toFixed(3)} h` : '—'],
          ]}
        />
      );
    }
    case 'output': {
      const opts = { ...defaultOutputOptions, ...fields.outputOptions };
      return (
        <Summary
          title={t('sectionPreview.output.title')}
          numericLabels
          rows={OUTPUT_SAMPLE_VALUES.map((n) => [String(n), formatOutputNumber(n, opts)])}
        />
      );
    }
    case 'history':
      return (
        <Summary
          title={t('editor.revisionsGroup')}
          rows={[
            [t('sectionPreview.history.publishedCount'), detail.revisions.length],
            [
              t('sectionPreview.general.published'),
              detail.latestPublishedRevision ? `V${detail.latestPublishedRevision.revisionNumber}` : t('library.unpublished'),
            ],
            [t('sectionPreview.history.openIssues'), issueCount],
          ]}
        />
      );
    default:
      return null;
  }
}
