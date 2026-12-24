import { Box, Stack, Typography } from '@mui/material';
import { useTranslation } from 'react-i18next';
import { typography } from '../../shared/tokens/designTokens';
import type { FluidicsCapability } from './methodFluidics';
import type { TemperatureCapability } from './methodTemperature';
import { accessoryDisplayName, accessorySummary, type AccessoryPane } from './MethodAccessoriesWorkspace';
import {
  defaultOutputOptions,
  formatOutputNumber,
  isEnergyMode,
  type EditableMethodDetail,
  type MethodFormFields,
} from './methodEditorStore';
import { methodTypeLabel } from './methodTypes';

export interface MethodSectionPreviewProps {
  section: string;
  detail: EditableMethodDetail;
  fields: MethodFormFields;
  issueCount?: number;
  availableAccessories?: AccessoryPane[];
  temperature?: TemperatureCapability | null;
  fluidicCapability?: FluidicsCapability | null;
}

const OUTPUT_SAMPLE_VALUES = [0.000123456, 0.987654, 123.456789, 123456.789] as const;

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
            <Typography component="dt" variant="body2" color="text.secondary" sx={{ textAlign: numericLabels ? 'right' : 'left' }}>
              {label}
            </Typography>
            <Typography
              component="dd"
              variant="body2"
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
            [t('sectionPreview.corrections.ordinate'), fields.measurementMode],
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
