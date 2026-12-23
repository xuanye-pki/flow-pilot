import '@fontsource-variable/noto-sans-sc/wght.css';
import Box from '@mui/material/Box';
import CssBaseline from '@mui/material/CssBaseline';
import { ThemeProvider } from '@mui/material/styles';
import type { Preview } from '@storybook/react-vite';
import { createWorkbenchTheme } from '../src/app/theme';
import '../src/shared/i18n';
import { spacing } from '../src/shared/tokens/designTokens';

const themes = {
  light: { standard: createWorkbenchTheme(false), compact: createWorkbenchTheme(false, 'compact') },
  dark: { standard: createWorkbenchTheme(true), compact: createWorkbenchTheme(true, 'compact') },
};

const preview: Preview = {
  globalTypes: {
    mode: { name: 'Theme', toolbar: { icon: 'mirror', items: ['light', 'dark'], dynamicTitle: true } },
    density: { name: 'Density', toolbar: { icon: 'component', items: ['standard', 'compact'], dynamicTitle: true } },
  },
  initialGlobals: { mode: 'light', density: 'standard' },
  parameters: { layout: 'fullscreen' },
  decorators: [(Story, { globals }) => {
    const mode = globals.mode === 'dark' ? 'dark' : 'light';
    const density = globals.density === 'compact' ? 'compact' : 'standard';
    return <ThemeProvider theme={themes[mode][density]}>
      <CssBaseline enableColorScheme />
      <Box component="main" lang="en-US" sx={{ p: `${spacing.workspacePadding}px`, maxWidth: '56rem', mx: 'auto' }}>
        <Story />
      </Box>
    </ThemeProvider>;
  }],
};

export default preview;
