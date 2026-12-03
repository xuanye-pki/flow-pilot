import { useEffect, useState, type FormEvent } from 'react';
import { ApiError } from '../../../../../web/flow-pilot-web/src/infrastructure/http/jsonRequest';
import { createChiantiReplayApiClient } from '../apiClient';
import type {
  ChiantiDefinition,
  ChiantiHistoryItem,
  ChiantiRun,
  ChiantiSample,
} from '../types/chiantiReplay';

import './chianti-guide.css';

const stages = ['方法发布', '选择样品', '准备确认', '扫描与计算', '结果登记'];
const api = createChiantiReplayApiClient();

function formatError(error: unknown) {
  if (error instanceof ApiError && error.status === 404) {
    return '无法读取回放记录，请检查运行链接及 Chianti 回放服务。';
  }
  return error instanceof Error ? error.message : '请求失败。';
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

  const version = run?.workflow ?? definition?.published;
  const plan = version?.plan ?? definition?.draft;
  const sample = run?.sample ?? samples.find(item => item.sampleId === sampleId);
  const step = !version ? 0 : !run ? 1 : run.state === 'AwaitingPreparation' ? 2 : run.state === 'Completed' ? 4 : 3;
  const failed = run?.state === 'Failed';

  function nextSample() {
    setRun(null);
    history.replaceState(null, '', location.pathname);
  }

  return (
    <div className="chianti-guide" lang="zh-CN">
      <header><strong>∿　Flow Pilot</strong><span>实验室分析软件</span><small>Chianti 单样品回放</small></header>
      <div className="shell">
        <aside>
          <nav aria-label="分析进度"><ol>{stages.map((name, i) => (
            <li key={name} className={definition && i < step ? 'done' : definition && i === step ? 'current' : ''}
              aria-current={definition && i === step ? 'step' : undefined}>
              <i aria-hidden="true">{definition && i < step ? '✓' : definition && i === step ? '●' : ''}</i>{name}
            </li>
          ))}</ol></nav>
          <a href="/">返回采集工作台</a>
        </aside>
        <main>
          <h1>{!definition ? 'Chianti 单样品分析' : failed ? '运行失败' : stages[step]}</h1>
          {error && <p role="alert">{error}</p>}
          {!definition && !error && <p role="status">正在加载工作流…</p>}
          {definition && plan && <>
            <p className="lead">{[
              '核对并发布本次分析使用的方法版本。', '选择已有样品，或登记一份新样品。',
              '按以下指引完成样品准备，确认后进入扫描与计算。',
              failed ? '请查看运行记录及失败原因。' : '正在执行本次分析，请等待运行结果。',
              '本次分析已完成，结果已登记。',
            ][step]}</p>
            <dl className="facts">
              <div><dt>样品编号</dt><dd>{sample?.number ?? '待选择'}</dd></div>
              <div><dt>样品名称</dt><dd>{sample?.name ?? '—'}</dd></div>
              <div><dt>方法版本</dt><dd>{version ? `v${version.revision} · 已发布` : '草稿'}</dd></div>
              <div><dt>模拟设备</dt><dd>SIM-CHIANTI-0001</dd></div>
            </dl>
            <section className="card">
              {step === 0 && <h2>Chianti 单样品分析</h2>}
              {step === 1 && <>
                <h2>待分析样品</h2>
                <label className="field">选择样品
                  <select value={sampleId} onChange={e => setSampleId(e.target.value)}>
                    <option value="">请选择样品</option>
                    {samples.map(s => <option key={s.sampleId} value={s.sampleId}>{s.number} · {s.name}</option>)}
                  </select>
                </label>
                <details open={samples.length === 0 || undefined}><summary>登记新样品</summary>
                  <form onSubmit={createSample}>
                    <label className="field">样品编号<input name="number" required maxLength={80} /></label>
                    <label className="field">样品名称<input name="name" required maxLength={160} /></label>
                    <button className="secondary" disabled={pending}>登记并选中</button>
                  </form>
                </details>
                <button className="primary" disabled={pending || !sampleId} onClick={() => void perform(async () => {
                  if (!version) return;
                  const started = await api.start(sampleId, version.versionId);
                  setRun(started);
                  history.replaceState(null, '', '?run=' + encodeURIComponent(started.runId));
                })}>开始分析</button>
              </>}
              {run?.state === 'AwaitingPreparation' && <Preparation key={run.runId} run={run} pending={pending}
                confirm={name => void perform(async () => setRun(await api.confirm(run.runId, name)))} />}
              {run && step === 3 && (failed ? <p role="alert">{run.failureReason ?? '运行未完成'}</p> :
                <div role="status"><h2>{run.state === 'Scanning' ? '正在扫描光谱' : '正在计算色度强度'}</h2>
                  <progress aria-label="分析进行中" /></div>)}
              {run?.result && <><h2>色度强度</h2><strong className="number">{run.result.colourIntensity}</strong></>}
              {run && <details><summary>运行详情与原始光谱</summary><RunTrace run={run} /></details>}
              {(step === 4 || failed) && <button className="primary" onClick={nextSample}>分析下一份样品</button>}
              <details open={step === 0 || undefined}><summary>方法参数与步骤</summary>
                <ol className="method-steps">{plan.steps.map(s => <li key={s.id}>{s.name}</li>)}</ol>
                <p>扫描范围 {plan.scan.startWavelengthNm} → {plan.scan.endWavelengthNm} nm · 间隔 {plan.scan.intervalNm} nm</p>
                <p>光程 {plan.binding.pathLengthMm} mm · 输入波长 {plan.binding.wavelengthsNm.join(' / ')} nm</p>
                <p>算法 {plan.binding.algorithmVersion} · 模拟数据源 {plan.simulatorSource}</p>
              </details>
              {!version && <button className="primary" disabled={pending} onClick={() => void perform(async () => {
                const published = await api.publish();
                setDefinition({ ...definition, published });
              })}>发布方法</button>}
            </section>
            <details className="card history"><summary>结果历史（{results.length}）</summary>
              {results.length === 0 && <p>暂无已登记结果。</p>}
              {results.map(item => <button key={item.resultId} className="record" disabled={pending}
                onClick={() => void perform(async () => setOpenedResult(await api.result(item.resultId)))}>
                {item.sample.number} · {item.sample.name} · v{item.revision} · {new Date(item.registeredAtUtc).toLocaleString()}
              </button>)}
              {openedResult?.result && <article><h2>已登记结果</h2><RunTrace run={openedResult} />
                <dl className="chianti-details">
                  <dt>色度强度</dt><dd>{openedResult.result.colourIntensity}</dd>
                  <dt>光程</dt><dd>{openedResult.result.pathLengthMm} mm</dd>
                  <dt>算法版本</dt><dd>{openedResult.result.algorithmVersion}</dd>
                  <dt>输入波长</dt><dd>{openedResult.workflow.plan.binding.wavelengthsNm.join(', ')} nm</dd>
                  <dt>计算 ID</dt><dd>{openedResult.result.calculationId}</dd>
                  <dt>登记时间</dt><dd>{new Date(openedResult.result.registeredAtUtc).toLocaleString()}</dd>
                </dl>
              </article>}
            </details>
          </>}
        </main>
      </div>
    </div>
  );
}

function Preparation({ run, pending, confirm }: { run: ChiantiRun; pending: boolean; confirm: (name: string) => void }) {
  const [checked, setChecked] = useState<string[]>([]);
  const [operator, setOperator] = useState('');
  const length = run.workflow.plan.binding.pathLengthMm;
  const instructions = [
    `核对样品标识为 ${run.sample.number}（${run.sample.name}）。`,
    `按已发布的方法 v${run.workflow.revision} 完成样品准备。`,
    `使用光程为 ${length} mm 的比色皿。`,
    '确认样品已就位，可以开始扫描。',
  ];
  const ready = checked.length === instructions.length && Boolean(operator.trim()) && !pending;
  return <div className="prep">
    <form onSubmit={e => { e.preventDefault(); if (ready) confirm(operator.trim()); }}>
      <h2>样品准备指引</h2>
      {instructions.map(text => <label className="check" key={text}>
        <input type="checkbox" checked={checked.includes(text)} disabled={pending} onChange={e => {
          setChecked(e.target.checked ? [...checked, text] : checked.filter(item => item !== text));
        }} />{text}
      </label>)}
      <div className="sign"><label className="field">准备确认人
        <input value={operator} onChange={e => setOperator(e.target.value)} maxLength={100} placeholder="输入人员姓名" disabled={pending} />
      </label><small aria-live="polite">已核对 {checked.length} / {instructions.length}</small></div>
      <button className="primary" disabled={!ready}>确认准备并扫描</button>
    </form>
    <div className="guide-art"><svg viewBox="0 0 180 245" role="img" aria-label="比色皿示意"><g stroke="#1c54ae" strokeWidth="2" fill="#e8f3ff"><path d="M44 39 76 18 135 23 105 45Z"/><path fill="#f6fbff" d="m53 36 24-14 46 3-22 15Z"/><path fill="#f4f9ff" d="M44 39 105 45 105 196 44 190Z"/><path d="m105 45 30-22v151l-30 22Z"/></g><path fill="#d6e9fc" d="m48 163 53 5v23l-53-5z"/><path stroke="#284a7b" fill="none" d="M45 201v13m60-10v13m-60-10 60 5m-55-8-5 3 5 3m50-1 5 3-5 3"/><text x="75" y="238" textAnchor="middle" fontFamily="sans-serif" fill="#184391">{length} mm</text></svg></div>
  </div>;
}

function RunTrace({ run }: { run: ChiantiRun }) {
  const acquisitionId = run.acquisitionId;
  const scanOutput = run.scanOutput;
  return (
    <>
      <p>{run.sample.number} · {run.sample.name} · 工作流 v{run.workflow.revision}</p>
      <ol aria-live="polite">
        {run.steps.map(({ step, state }) => <li key={step.id}>{step.name} · {state}</li>)}
      </ol>
      <p>{run.preparation.reason}</p>
      <dl className="chianti-details">
        <dt>运行 ID</dt><dd>{run.runId}</dd>
        <dt>样品 ID</dt><dd>{run.sample.sampleId}</dd>
        <dt>工作流版本 ID</dt><dd>{run.workflow.versionId}</dd>
        <dt>开始等待制样</dt><dd>{new Date(run.preparation.waitingSinceUtc).toLocaleString()}</dd>
        {run.preparation.confirmedAtUtc && (
          <>
            <dt>准备确认人</dt>
            <dd>{run.preparation.operatorName} · {new Date(run.preparation.confirmedAtUtc).toLocaleString()}</dd>
          </>
        )}
        {acquisitionId && (
          <>
            <dt>采集 ID</dt>
            <dd><a href={`/api/acquisitions/${acquisitionId}`}>{acquisitionId}</a></dd>
          </>
        )}
        {scanOutput && (
          <>
            <dt>操作 ID</dt><dd>{scanOutput.spectrum.operationId}</dd>
            <dt>原谱 ID</dt><dd>{scanOutput.spectrum.artifactId}</dd>
            <dt>光谱点数</dt><dd>{scanOutput.spectrum.pointCount}</dd>
            <dt>模拟数据源</dt><dd>{scanOutput.simulatorSource}</dd>
          </>
        )}
      </dl>
      {scanOutput && (
        <a
          href={`/api/acquisitions/${scanOutput.spectrum.acquisitionId}/sp`}
          download={`${scanOutput.spectrum.artifactId}.sp`}
        >
          下载原始光谱 (.sp)
        </a>
      )}
    </>
  );
}
