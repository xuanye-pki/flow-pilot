import { createTheme } from '@mui/material/styles';

export function createWorkbenchTheme(dark: boolean) {
  return createTheme({
    palette: {
      mode: dark ? 'dark' : 'light',
      primary: { main: dark ? '#bda5ff' : '#4600b9' },
      background: { default: dark ? '#201d27' : '#f3f0f7', paper: dark ? '#25222d' : '#fff' },
      divider: dark ? '#413b4d' : '#e6e1ec',
    },
    shape: { borderRadius: 6 },
    typography: {
      fontFamily: '"Segoe UI", "Microsoft YaHei UI", system-ui, sans-serif',
      button: { textTransform: 'none', fontWeight: 600 },
    },
    components: {
      MuiButton: { defaultProps: { disableElevation: true, size: 'small' } },
      MuiTextField: { defaultProps: { size: 'small' } },
      MuiIconButton: { defaultProps: { size: 'small' } },
    },
  });
}
