import { useEffect, useState, type MouseEvent } from 'react';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Snackbar from '@mui/material/Snackbar';
import CloseIcon from '@mui/icons-material/Close';
import CropSquareIcon from '@mui/icons-material/CropSquare';
import FilterNoneIcon from '@mui/icons-material/FilterNone';
import RemoveIcon from '@mui/icons-material/Remove';

export function isWailsWindow(location: Pick<Location, 'search' | 'hostname'>): boolean {
  return location.hostname === 'wails.localhost' && new URLSearchParams(location.search).get('host') === 'wails';
}

const getWindow = async () => (await import('@wailsio/runtime')).Window;

type Command = { label: string; run(): void | Promise<void>; disabled?: boolean };

export function DesktopChrome({ area, save, closeDocument, view, canClose }: {
  area: 'menu' | 'controls';
  save?: () => void | Promise<void>;
  closeDocument?: () => void | Promise<void>;
  view?: Command[];
  canClose?: () => boolean;
}) {
  const [maximized, setMaximized] = useState(false);
  const [error, setError] = useState('');
  const [menu, setMenu] = useState<{ anchor: HTMLElement; name: string }>();
  useEffect(() => {
    if (area !== 'controls') return;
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
  }, [area]);

  const minimize = async () => (await getWindow()).Minimise();
  const toggleMaximize = async () => {
    const host = await getWindow();
    await host.ToggleMaximise();
    setMaximized(await host.IsMaximised());
  };
  const close = async () => {
    if (canClose && !canClose()) {
      setError('请先保存或关闭有未完成编辑的文档，再退出。');
      return;
    }
    await (await getWindow()).Close();
  };
  const invoke = (run: Command['run']) => {
    setMenu(undefined);
    void Promise.resolve().then(run).catch(() => setError('窗口操作失败。'));
  };
  const groups: { name: string; items: Command[] }[] = [
    { name: '文件', items: [
      { label: '保存当前文档', run: save ?? (() => {}), disabled: !save },
      { label: '关闭当前文档', run: closeDocument ?? (() => {}), disabled: !closeDocument },
    ] },
    { name: '视图', items: view ?? [] },
    { name: '窗口', items: [
      { label: '最小化窗口', run: minimize },
      { label: '最大化／还原窗口', run: toggleMaximize },
      { label: '退出 Flow Pilot', run: close },
    ] },
  ];
  const selected = groups.find((group) => group.name === menu?.name);

  return <>
    {area === 'menu' ? <nav className="wb-desktop-menu" aria-label="桌面菜单">
      {groups.map(({ name }, i) => <Button key={name} id={`desktop-menu-${i}`} color="inherit" aria-haspopup="menu"
        aria-expanded={menu?.name === name} onClick={(event: MouseEvent<HTMLElement>) => setMenu({ name, anchor: event.currentTarget })}>
        {name}
      </Button>)}
      <Menu anchorEl={menu?.anchor ?? null} open={Boolean(menu)} onClose={() => setMenu(undefined)}
        slotProps={{ list: { 'aria-labelledby': menu?.anchor.id } }}>
        {selected?.items.map(({ label, run, disabled }) =>
          <MenuItem key={label} disabled={disabled} onClick={() => invoke(run)}>{label}</MenuItem>)}
      </Menu>
    </nav> : <div className="wb-desktop-controls" role="group" aria-label="窗口控制">
      <IconButton aria-label="最小化" color="inherit" onClick={() => invoke(minimize)}><RemoveIcon /></IconButton>
      <IconButton aria-label={maximized ? '还原窗口' : '最大化'} color="inherit" onClick={() => invoke(toggleMaximize)}>
        {maximized ? <FilterNoneIcon /> : <CropSquareIcon />}
      </IconButton>
      <IconButton aria-label="关闭窗口" color="inherit" onClick={() => invoke(close)}><CloseIcon /></IconButton>
    </div>}
    <Snackbar open={Boolean(error)} autoHideDuration={4500} onClose={() => setError('')} message={error} />
  </>;
}
