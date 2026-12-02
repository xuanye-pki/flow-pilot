import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import './styles.css';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

const Page = import.meta.env.DEV && location.pathname === '/chianti-replay'
  ? (await import('../../../spike/chianti/web/src/components/ChiantiReplayPage')).ChiantiReplayPage
  : App;

createRoot(root).render(
  <StrictMode>
    <Page />
  </StrictMode>,
);
