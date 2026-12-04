import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

import '@fontsource-variable/noto-sans-sc/wght.css';

const demo = new URLSearchParams(location.search).get('demo');
const openWorkflow = demo === 'workflow';
const { Workbench } = await import('./app/Workbench');

createRoot(root).render(
  <StrictMode>
    <Workbench simulationOnly={demo === '1' || openWorkflow} openWorkflow={openWorkflow} />
  </StrictMode>,
);
