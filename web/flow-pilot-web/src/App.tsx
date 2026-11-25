import { useState } from 'react';

export function App() {
  const [status, setStatus] = useState('尚未检查');
  const [checking, setChecking] = useState(false);

  async function checkServer() {
    setChecking(true);
    setStatus('正在连接服务…');

    try {
      const response = await fetch('/health/live', {
        signal: AbortSignal.timeout(5000),
        cache: 'no-store',
      });
      if (!response.ok || (await response.text()) !== 'Healthy') {
        throw new Error('Unexpected health response');
      }
      setStatus('服务连接正常');
    } catch {
      setStatus('暂时无法连接服务，请确认服务已启动后重试。');
    } finally {
      setChecking(false);
    }
  }

  return (
    <main>
      <p className="eyebrow">FLOW PILOT</p>
      <h1>开发环境已就绪</h1>
      <p>项目骨架已建立，测量功能将在后续开发阶段接入。</p>
      <section aria-labelledby="connection-heading">
        <h2 id="connection-heading">服务连接</h2>
        <p role="status" aria-live="polite">{status}</p>
        <button type="button" onClick={checkServer} disabled={checking}>
          {checking ? '正在检查…' : '检查服务状态'}
        </button>
      </section>
    </main>
  );
}
