import Button from '@mui/material/Button';
import Paper from '@mui/material/Paper';
import TextField from '@mui/material/TextField';
import { ThemeProvider } from '@mui/material/styles';
import { render, screen } from '@testing-library/react';
import { expect, it } from 'vitest';
import { createWorkbenchTheme } from './theme';

it('uses the workbench accent and surface in each color mode', () => {
  function controls(dark: boolean) {
    return (
      <ThemeProvider theme={createWorkbenchTheme(dark)}>
        <Paper elevation={4} data-testid="surface">
          <Button variant="contained">Save</Button>
        </Paper>
      </ThemeProvider>
    );
  }

  const { rerender } = render(controls(false));
  expect(screen.getByRole('button', { name: 'Save' })).toHaveStyle({ backgroundColor: '#4600B9', color: '#FFFFFF' });
  expect(screen.getByTestId('surface')).toHaveStyle({ backgroundColor: '#FFFFFF' });

  rerender(controls(true));
  expect(screen.getByRole('button', { name: 'Save' })).toHaveStyle({ backgroundColor: '#C5A4FF', color: '#201333' });
  expect(screen.getByTestId('surface')).toHaveStyle({ backgroundColor: '#202127', backgroundImage: 'none' });
});

it('applies compact input and button dimensions independently of color mode', () => {
  function controls(density: 'standard' | 'compact') {
    return (
      <ThemeProvider theme={createWorkbenchTheme(true, density)}>
        <TextField label="Sample" />
        <Button>Save</Button>
      </ThemeProvider>
    );
  }

  const { rerender } = render(controls('standard'));
  expect(screen.getByRole('textbox', { name: 'Sample' })).toHaveStyle({ height: '30px' });
  expect(screen.getByRole('button', { name: 'Save' })).toHaveStyle({ minHeight: '30px' });

  rerender(controls('compact'));
  expect(screen.getByRole('textbox', { name: 'Sample' })).toHaveStyle({ height: '26px' });
  expect(screen.getByRole('button', { name: 'Save' })).toHaveStyle({ minHeight: '26px' });
});
