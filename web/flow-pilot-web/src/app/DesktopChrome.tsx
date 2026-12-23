import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import IconButton from '@mui/material/IconButton';
import Snackbar from '@mui/material/Snackbar';
import { Copy, Minus, Square, X } from 'lucide-react';

import { isWailsHostLocation } from '../infrastructure/http/desktopRuntime';

export const isWailsWindow = isWailsHostLocation;

const getWindow = async () => (await import('@wailsio/runtime')).Window;

export function DesktopChrome({ canClose }: {
  canClose?: () => boolean;
}) {
  const { t } = useTranslation('shell');
  const [maximized, setMaximized] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    let active = true;
    let request = 0;
    const refresh = () => {
      const id = ++request;
      void getWindow().then((host) => host.IsMaximised()).then((value) => {
        if (active && id === request) setMaximized(value);
      }).catch(() => { /* The window can be disposed before a pending refresh replies. */ });
    };
    refresh();
    window.addEventListener('resize', refresh);
    window.addEventListener('focus', refresh);
    return () => {
      active = false;
      window.removeEventListener('resize', refresh);
      window.removeEventListener('focus', refresh);
    };
  }, []);

  const minimize = async () => (await getWindow()).Minimise();
  const toggleMaximize = async () => {
    const host = await getWindow();
    await host.ToggleMaximise();
    setMaximized(await host.IsMaximised());
  };
  const close = async () => {
    if (canClose && !canClose()) {
      setError(t('desktop.saveBeforeExit'));
      return;
    }
    await (await getWindow()).Close();
  };
  const invoke = (run: () => void | Promise<void>) => {
    void Promise.resolve().then(run).catch(() => setError(t('desktop.actionFailed')));
  };

  return <>
    <div className="wb-desktop-controls" role="group" aria-label={t('desktop.controlsAriaLabel')}>
      <IconButton aria-label={t('desktop.minimize')} color="inherit" onClick={() => invoke(minimize)}><Minus size={14} aria-hidden="true" /></IconButton>
      <IconButton aria-label={maximized ? t('desktop.restore') : t('desktop.maximize')} color="inherit" onClick={() => invoke(toggleMaximize)}>
        {maximized ? <Copy size={12} aria-hidden="true" /> : <Square size={12} aria-hidden="true" />}
      </IconButton>
      <IconButton aria-label={t('desktop.close')} color="inherit" onClick={() => invoke(close)}><X size={14} aria-hidden="true" /></IconButton>
    </div>
    <Snackbar open={Boolean(error)} autoHideDuration={4500} onClose={() => setError('')} message={error} />
  </>;
}
