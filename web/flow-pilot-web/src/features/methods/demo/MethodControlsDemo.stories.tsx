import type { Meta, StoryObj } from '@storybook/react-vite';
import { i18n } from '../../../shared/i18n';
import { MethodControlsDemo } from './MethodControlsDemo';

const meta = { title: i18n.t('methods:demo.storyTitle'), component: MethodControlsDemo } satisfies Meta<typeof MethodControlsDemo>;
export default meta;
type Story = StoryObj<typeof meta>;

export const WithInstrumentType: Story = { name: i18n.t('methods:demo.storyWithType'), args: { showInstrumentType: true } };
export const DefaultInstrumentType: Story = { name: i18n.t('methods:demo.storyDefaultType'), args: { showInstrumentType: false } };
