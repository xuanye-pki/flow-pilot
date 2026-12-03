import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import '../../../../web/flow-pilot-web/src/styles.css';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

let page;
if (location.pathname === '/chianti-replay') {
  const { ChiantiReplayPage } = await import('./components/ChiantiReplayPage');
  page = <ChiantiReplayPage />;
} else {
  const { Workbench } = await import('../../../../web/flow-pilot-web/src/app/Workbench');
  page = <Workbench />;
}

createRoot(root).render(
  <StrictMode>
    {page}
  </StrictMode>,
);
