import type { AcquisitionRecord } from '../types/api';

export interface AcquisitionHistoryListProps {
  acquisitions: readonly AcquisitionRecord[];
  totalCount: number;
  error?: string | null;
  selectedId: string | null;
  onSelect: (acquisitionId: string) => void;
}

export function AcquisitionHistoryList({
  acquisitions,
  totalCount,
  error,
  selectedId,
  onSelect,
}: AcquisitionHistoryListProps) {
  return (
    <section className="panel history-panel" aria-labelledby="history-heading">
      <div className="panel-header">
        <h2 id="history-heading">Acquisition History</h2>
        <span className="panel-subtitle">{error ? 'Unavailable' : `${totalCount} total`}</span>
      </div>

      {error && (
        <p className="form-error" role="alert">History unavailable: {error}</p>
      )}

      {acquisitions.length === 0 ? (
        !error && <p className="empty-hint">No acquisitions recorded yet.</p>
      ) : (
        <ul className="history-list" aria-label="Acquisitions">
          {acquisitions.map((acq) => {
            const isSelected = acq.acquisitionId === selectedId;
            return (
              <li key={acq.acquisitionId}>
                <button
                  type="button"
                  className={`history-item ${isSelected ? 'history-item-selected' : ''}`}
                  onClick={() => onSelect(acq.acquisitionId)}
                  aria-current={isSelected ? 'true' : undefined}
                >
                  <div className="history-item-top">
                    <span className="history-label">
                      {acq.sampleLabel || acq.acquisitionId.slice(0, 8)}
                    </span>
                    <span className={`state-badge state-${acq.state.toLowerCase()}`}>
                      {acq.state}
                    </span>
                  </div>
                  <div className="history-item-meta">
                    <span>
                      {acq.methodSnapshot.startWavelengthNm}→{acq.methodSnapshot.endWavelengthNm} nm
                    </span>
                    <span>
                      {acq.coverageState} ({acq.receivedPointCount}/{acq.expectedPointCount})
                    </span>
                  </div>
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
