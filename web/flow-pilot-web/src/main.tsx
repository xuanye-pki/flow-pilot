import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import './styles.css';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

let page;
if (import.meta.env.DEV && location.pathname === '/chianti-replay') {
  const { ChiantiReplayPage } = await import('../../../spike/chianti/web/src/components/ChiantiReplayPage');
  page = <ChiantiReplayPage />;
} else {
  const { Workbench } = await import('./app/Workbench');
  page = <Workbench simulationOnly={new URLSearchParams(location.search).get('demo') === '1'} />;
}

createRoot(root).render(
  <StrictMode>
    {page}
  </StrictMode>,
);
