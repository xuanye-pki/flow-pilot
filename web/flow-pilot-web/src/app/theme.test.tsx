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
      <TextField required label="Reference" error helperText="Missing" />
      <TextField select label="Native mode" slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}>
        <option>A</option>
      </TextField>
      <FormTextField label="Sample" error helperText="Required" />
      <FormTextField label="Mode" select defaultValue="a" error helperText="Unavailable">
        <MenuItem value="a">A</MenuItem>
      </FormTextField>
      <FormTextField label="Device" select slotProps={{ select: { native: true } }}>
        <option>One</option>
      </FormTextField>
    </ThemeProvider>,
  );
  const reference = screen.getByRole('textbox', { name: /Reference/ });
  expect(reference).toBeInvalid();
  expect(reference).toHaveAccessibleDescription('Missing');
  expect(screen.getByRole('combobox', { name: 'Native mode' })).toHaveValue('A');
  expect(screen.getByRole('textbox', { name: 'Sample' })).toHaveAccessibleDescription('Required');
  expect(screen.getByRole('combobox', { name: /Mode/ })).toHaveAccessibleDescription('Unavailable');
  expect(screen.getByRole('combobox', { name: 'Device' })).toHaveValue('One');
});
