import { useEffect, useState, type FormEvent } from 'react';
import { ApiError, createChiantiReplayApiClient } from '../services/apiClient';
import type {
  ChiantiDefinition,
  ChiantiHistoryItem,
  ChiantiRun,
  ChiantiSample,
} from '../types/chiantiReplay';

const api = createChiantiReplayApiClient();

function formatError(error: unknown) {
  if (error instanceof ApiError && error.status === 404) {
    return 'Replay record unavailable. Start the development hosts with Chianti replay enabled.';
  }
  return error instanceof Error ? error.message : 'The request failed.';
}

function isAdvancing(state: ChiantiRun['state']) {
  return state === 'Scanning' || state === 'Calculating';
}

export function ChiantiReplayPage() {
  const [definition, setDefinition] = useState<ChiantiDefinition | null>(null);
  const [samples, setSamples] = useState<ChiantiSample[]>([]);
  const [sampleId, setSampleId] = useState('');
  const [run, setRun] = useState<ChiantiRun | null>(null);
  const [results, setResults] = useState<ChiantiHistoryItem[]>([]);
  const [openedResult, setOpenedResult] = useState<ChiantiRun | null>(null);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    const runId = new URLSearchParams(location.search).get('run');
    void Promise.all([api.definition(), api.samples(), api.results(), runId ? api.run(runId) : null])
      .then(([initialDefinition, initialSamples, initialResults, initialRun]) => {
        if (cancelled) return;
        setDefinition(initialDefinition);
        setSamples(initialSamples);
        setSampleId(initialRun?.sample.sampleId ?? initialSamples[0]?.sampleId ?? '');
        setResults(initialResults);
        setRun(initialRun);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(formatError(err));
      });
    return () => { cancelled = true; };
  }, []);

  const activeRunId = run && isAdvancing(run.state) ? run.runId : null;
  useEffect(() => {
    if (!activeRunId) return;
    let cancelled = false;
    let timeout: ReturnType<typeof setTimeout>;

    async function poll(id: string) {
      try {
        const current = await api.run(id);
        if (cancelled) return;
        if (current.state === 'Completed') {
          const history = await api.results();
          if (cancelled) return;
          setResults(history);
        }
        setRun(current);
        setError(null);
        if (isAdvancing(current.state)) timeout = setTimeout(() => void poll(id), 500);
      } catch (err) {
        if (cancelled) return;
        setError(formatError(err));
        timeout = setTimeout(() => void poll(id), 1500);
      }
    }

    void poll(activeRunId);
    return () => {
      cancelled = true;
      clearTimeout(timeout);
    };
  }, [activeRunId]);

  async function perform(action: () => Promise<void>) {
    setPending(true);
    setError(null);
    try {
      await action();
    } catch (err) {
      setError(formatError(err));
    } finally {
      setPending(false);
    }
  }

  function createSample(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const fields = new FormData(form);
    void perform(async () => {
      const sample = await api.createSample(String(fields.get('number')), String(fields.get('name')));
      setSamples((previous) => [...previous, sample]);
      setSampleId(sample.sampleId);
      form.reset();
    });
  }

  function confirmPreparation(event: FormEvent<HTMLFormElement>, runId: string) {
    event.preventDefault();
    const fields = new FormData(event.currentTarget);
    void perform(async () => setRun(await api.confirm(runId, String(fields.get('operatorName')))));
  }

  const version = definition?.published;
  const plan = version?.plan ?? definition?.draft;
  const hasUnfinishedRun = run && run.state !== 'Completed' && run.state !== 'Failed';

  return (
    <main className="console-main chianti-replay">
      <a href="/">Independent acquisition console</a>
      <h1>Chianti single-sample analysis</h1>
      {error && <p role="alert">{error}</p>}
      {plan && definition && (
        <section className="panel" aria-labelledby="workflow-heading">
          <h2 id="workflow-heading">Workflow definition</h2>
          <p>{version ? `Published version ${version.revision}` : 'Draft'}</p>
          <ol>{plan.steps.map((step) => <li key={step.id}>{step.name}</li>)}</ol>
          <p>
            Scan {plan.scan.startWavelengthNm}–{plan.scan.endWavelengthNm} nm
            in {plan.scan.intervalNm} nm steps using {plan.simulatorSource}.
          </p>
          <p>
            Colour intensity uses the scan’s saved absorbance spectrum at {plan.binding.wavelengthsNm.join(', ')} nm,
            with a {plan.binding.pathLengthMm} mm path length and {plan.binding.algorithmVersion}.
          </p>
          {!version && (
            <button type="button" disabled={pending} onClick={() => void perform(async () => {
              const published = await api.publish();
              setDefinition({ ...definition, published });
            })}>Publish workflow</button>
          )}
        </section>
      )}
      {definition && (
        <section className="panel" aria-labelledby="sample-heading">
          <h2 id="sample-heading">Sample</h2>
          <form className="chianti-form" onSubmit={createSample}>
            <label>Sample number <input name="number" required maxLength={80} /></label>
            <label>Sample name <input name="name" required maxLength={160} /></label>
            <button type="submit" disabled={pending}>Add sample</button>
          </form>
          <div className="chianti-form">
            <label>
              Select sample
              <select value={sampleId} onChange={(event) => setSampleId(event.target.value)}>
                <option value="">Choose a sample</option>
                {samples.map((sample) => (
                  <option key={sample.sampleId} value={sample.sampleId}>{sample.number} · {sample.name}</option>
                ))}
              </select>
            </label>
            <button type="button" disabled={pending || !version || !sampleId || Boolean(hasUnfinishedRun)}
              onClick={() => {
                if (!version || !sampleId) return;
                void perform(async () => {
                  const started = await api.start(sampleId, version.versionId);
                  setRun(started);
                  history.replaceState(null, '', '?run=' + encodeURIComponent(started.runId));
                });
              }}>Start analysis</button>
          </div>
        </section>
      )}
      {run && (
        <section className="panel" aria-labelledby="run-heading">
          <h2 id="run-heading">Current run</h2>
          <RunTrace run={run} />
          {run.failureReason && <p role="alert">{run.failureReason}</p>}
          {run.state === 'AwaitingPreparation' && (
            <form className="chianti-form" onSubmit={(event) => confirmPreparation(event, run.runId)}>
              <label>Operator name <input name="operatorName" required maxLength={100} /></label>
              <button type="submit" disabled={pending}>Confirm preparation</button>
            </form>
          )}
        </section>
      )}
      {definition && (
        <section className="panel" aria-labelledby="history-heading">
          <h2 id="history-heading">Result history</h2>
          {results.length === 0 ? <p>No results registered.</p> : (
            <ul>
              {results.map((item) => (
                <li key={item.resultId}>
                  <button type="button" disabled={pending} onClick={() => void perform(async () => {
                    setOpenedResult(await api.result(item.resultId));
                  })}>
                    {item.sample.number} · {item.sample.name} · v{item.revision} · {new Date(item.registeredAtUtc).toLocaleString()}
                  </button>
                </li>
              ))}
            </ul>
          )}
          {openedResult?.result && (
            <article>
              <h3>Registered result</h3>
              <RunTrace run={openedResult} />
              <dl className="chianti-details">
                <dt>Colour intensity</dt><dd>{openedResult.result.colourIntensity}</dd>
                <dt>Path length</dt><dd>{openedResult.result.pathLengthMm} mm</dd>
                <dt>Algorithm version</dt><dd>{openedResult.result.algorithmVersion}</dd>
                <dt>Input wavelengths</dt><dd>{openedResult.workflow.plan.binding.wavelengthsNm.join(', ')} nm</dd>
                <dt>Calculation ID</dt><dd>{openedResult.result.calculationId}</dd>
                <dt>Registered at</dt><dd>{new Date(openedResult.result.registeredAtUtc).toLocaleString()}</dd>
              </dl>
            </article>
          )}
        </section>
      )}
    </main>
  );
}

function RunTrace({ run }: { run: ChiantiRun }) {
  const acquisitionId = run.acquisitionId;
  const scanOutput = run.scanOutput;
  return (
    <>
      <p>{run.sample.number} · {run.sample.name} · workflow v{run.workflow.revision}</p>
      <ol aria-live="polite">
        {run.steps.map(({ step, state }) => <li key={step.id}>{step.name} · {state}</li>)}
      </ol>
      <p>{run.preparation.reason}</p>
      <dl className="chianti-details">
        <dt>Run ID</dt><dd>{run.runId}</dd>
        <dt>Sample ID</dt><dd>{run.sample.sampleId}</dd>
        <dt>Workflow version ID</dt><dd>{run.workflow.versionId}</dd>
        <dt>Preparation wait</dt><dd>{new Date(run.preparation.waitingSinceUtc).toLocaleString()}</dd>
        {run.preparation.confirmedAtUtc && (
          <>
            <dt>Confirmed by</dt>
            <dd>{run.preparation.operatorName} · {new Date(run.preparation.confirmedAtUtc).toLocaleString()}</dd>
          </>
        )}
        {acquisitionId && (
          <>
            <dt>Acquisition ID</dt>
            <dd><a href={`/api/acquisitions/${acquisitionId}`}>{acquisitionId}</a></dd>
          </>
        )}
        {scanOutput && (
          <>
            <dt>Operation ID</dt><dd>{scanOutput.spectrum.operationId}</dd>
            <dt>Artifact ID</dt><dd>{scanOutput.spectrum.artifactId}</dd>
            <dt>Spectrum points</dt><dd>{scanOutput.spectrum.pointCount}</dd>
            <dt>Simulator source</dt><dd>{scanOutput.simulatorSource}</dd>
          </>
        )}
      </dl>
      {scanOutput && (
        <a
          href={`/api/acquisitions/${scanOutput.spectrum.acquisitionId}/sp`}
          download={`${scanOutput.spectrum.artifactId}.sp`}
        >
          Download original spectrum (.sp)
        </a>
      )}
    </>
  );
}
