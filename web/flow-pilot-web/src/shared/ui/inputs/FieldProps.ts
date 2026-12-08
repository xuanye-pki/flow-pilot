import type { ReactNode, Ref } from 'react';

export interface FieldProps<T> {
  id?: string;
  name?: string;
  label?: ReactNode;
  value: T;
  onChange: (value: T) => void;
  onBlur?: () => void;
  inputRef?: Ref<HTMLInputElement>;
  required?: boolean;
  disabled?: boolean;
  readOnly?: boolean;
  error?: boolean;
  helperText?: ReactNode;
  warning?: ReactNode;
  pending?: ReactNode;
}
