import Alert from '@mui/material/Alert';
import { InstrumentManagementPanel } from './InstrumentManagementPanel';
import type { InstrumentApiClient, RegisteredInstrument, WorkstationInstrumentSelection } from './instrumentApi';

interface InstrumentsWorkspaceProps {
  api: InstrumentApiClient | undefined;
  selection: WorkstationInstrumentSelection | null | undefined;
  instruments: RegisteredInstrument[];
  instrumentLinkState?: string;
  statusInstrumentId?: string;
  onInstrumentsChanged: (instruments: RegisteredInstrument[]) => void;
  onSelectionChanged: () => Promise<void>;
}

export function InstrumentsWorkspace({
  api,
  selection,
  instruments,
  instrumentLinkState,
  statusInstrumentId,
  onInstrumentsChanged,
  onSelectionChanged,
}: InstrumentsWorkspaceProps) {
  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>仪器管理</h1><p>仪器登记与工作站当前连接</p></div></header>
    {api && selection ?
      <div className="wb-controls wb-instrument-list"><InstrumentManagementPanel api={api}
        selection={selection} instruments={instruments}
        instrumentLinkState={instrumentLinkState} statusInstrumentId={statusInstrumentId}
        onInstrumentsChanged={onInstrumentsChanged} onSelectionChanged={onSelectionChanged} /></div> :
      <Alert severity="info">当前仪器管理状态不可用。确认 Server 可达后重试。</Alert>}
  </div>;
}
