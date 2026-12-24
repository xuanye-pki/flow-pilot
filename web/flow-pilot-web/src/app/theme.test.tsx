import Button from '@mui/material/Button';
import Paper from '@mui/material/Paper';
import TextField from '@mui/material/TextField';
import { ThemeProvider } from '@mui/material/styles';
import { render, screen } from '@testing-library/react';
import { expect, it } from 'vitest';
import { createWorkbenchTheme } from './theme';
import { FormTextField } from '../shared/ui/form';
import MenuItem from '@mui/material/MenuItem';

it('connects MUI text and select adapters to the shared field label and feedback', () => {
  render(
    <ThemeProvider theme={createWorkbenchTheme(false)}>
      <FormTextField label="Sample" error helperText="Required" />
      <FormTextField label="Mode" select defaultValue="a" error helperText="Unavailable">
        <MenuItem value="a">A</MenuItem>
      </FormTextField>
      <FormTextField label="Device" select slotProps={{ select: { native: true } }}>
        <option>One</option>
      </FormTextField>
    </ThemeProvider>,
  );
  expect(screen.getByRole('textbox', { name: 'Sample' })).toHaveAccessibleDescription('Required');
  expect(screen.getByRole('combobox', { name: /Mode/ })).toHaveAccessibleDescription('Unavailable');
  expect(screen.getByRole('combobox', { name: 'Device' })).toHaveValue('One');
});

it('keeps labels above outlined controls and links invalid values to their messages', () => {
  render(
    <ThemeProvider theme={createWorkbenchTheme(false)}>
      <TextField required label="Sample" error helperText="Required" />
      <TextField select label="Mode" slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}>
        <option>A</option>
      </TextField>
    </ThemeProvider>,
  );
  const sample = screen.getByRole('textbox', { name: /Sample/ });
  expect(sample).toBeInvalid();
  expect(sample).toHaveAccessibleDescription('Required');
  expect(screen.getByText('Required')).toHaveStyle({ marginLeft: '0px', color: '#B42318' });
  const mode = screen.getByRole('combobox', { name: 'Mode' });
  expect(mode).toHaveStyle({ height: '30px' });
  for (const control of [sample, mode]) {
    expect(document.querySelector(`label[for="${control.id}"]`)).toHaveStyle({
      position: 'static', transform: 'none', fontSize: '12px', marginBottom: '4px',
    });
    expect(control.parentElement?.querySelector('legend')).toHaveStyle({ display: 'none' });
  }
});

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
