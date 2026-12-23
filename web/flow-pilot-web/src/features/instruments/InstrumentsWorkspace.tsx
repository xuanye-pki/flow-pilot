import Alert from '@mui/material/Alert';
import { useTranslation } from 'react-i18next';
import { InstrumentManagementPanel } from './InstrumentManagementPanel';
import type { InstrumentApiClient, RegisteredInstrument, WorkstationInstrumentSelection } from './instrumentApi';

interface InstrumentsWorkspaceProps {
  api: InstrumentApiClient | undefined;
  selection: WorkstationInstrumentSelection | null | undefined;
  instruments: RegisteredInstrument[];
  instrumentLinkState?: string;
  statusInstrumentId?: string;
  canAcceptNewWork?: boolean;
  onInstrumentsChanged: (instruments: RegisteredInstrument[]) => void;
  onSelectionChanged: () => Promise<void>;
}

export function InstrumentsWorkspace({
  api,
  selection,
  instruments,
  instrumentLinkState,
  statusInstrumentId,
  canAcceptNewWork,
  onInstrumentsChanged,
  onSelectionChanged,
}: InstrumentsWorkspaceProps) {
  const { t } = useTranslation('instruments');
  return api && selection ? <InstrumentManagementPanel api={api}
    selection={selection} instruments={instruments}
    instrumentLinkState={instrumentLinkState} statusInstrumentId={statusInstrumentId} canAcceptNewWork={canAcceptNewWork}
    onInstrumentsChanged={onInstrumentsChanged} onSelectionChanged={onSelectionChanged} /> :
    <Alert severity="info">{t('workspace.unavailable')}</Alert>;
}
