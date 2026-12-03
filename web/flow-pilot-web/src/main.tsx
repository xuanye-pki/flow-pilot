import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

const root = document.getElementById('root');
if (!root) throw new Error('The application root is missing.');

import '@fontsource-variable/noto-sans-sc/wght.css'

const { Workbench } = await import('./app/Workbench');
const page = <Workbench simulationOnly={new URLSearchParams(location.search).get('demo') === '1'} />;

createRoot(root).render(
  <StrictMode>
    {page}
  </StrictMode>,
);
