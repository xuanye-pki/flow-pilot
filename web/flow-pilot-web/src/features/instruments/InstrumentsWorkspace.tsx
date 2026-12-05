import Alert from '@mui/material/Alert';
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
  return api && selection ? <InstrumentManagementPanel api={api}
    selection={selection} instruments={instruments}
    instrumentLinkState={instrumentLinkState} statusInstrumentId={statusInstrumentId} canAcceptNewWork={canAcceptNewWork}
    onInstrumentsChanged={onInstrumentsChanged} onSelectionChanged={onSelectionChanged} /> :
    <Alert severity="info">当前仪器管理状态不可用。确认 Server 可达后重试。</Alert>;
}
