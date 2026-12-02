import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from '../../../../web/flow-pilot-web/src/App';
import '../../../../web/flow-pilot-web/src/styles.css';
import { ChiantiReplayPage } from './components/ChiantiReplayPage';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

createRoot(root).render(
  <StrictMode>
    {location.pathname === '/chianti-replay' ? <ChiantiReplayPage /> : <App />}
  </StrictMode>,
);
