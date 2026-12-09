import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

import '@fontsource-variable/noto-sans-sc/wght.css';

import { initializeDesktopRuntime } from './infrastructure/http/desktopRuntime';

const offlineWorkflow = new URLSearchParams(location.search).get('demo') === 'workflow';
const [{ Workbench }] = await Promise.all([
  import('./app/Workbench'),
  initializeDesktopRuntime(),
]);

createRoot(root).render(
  <StrictMode>
    <Workbench offlineWorkflow={offlineWorkflow} />
  </StrictMode>,
);
