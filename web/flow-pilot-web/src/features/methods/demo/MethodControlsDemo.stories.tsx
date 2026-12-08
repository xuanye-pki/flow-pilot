import type { Meta, StoryObj } from '@storybook/react-vite';
import { MethodControlsDemo } from './MethodControlsDemo';

const meta = { title: '表单控件/新建方法示例', component: MethodControlsDemo } satisfies Meta<typeof MethodControlsDemo>;
export default meta;
type Story = StoryObj<typeof meta>;

export const WithInstrumentType: Story = { name: '显示仪器类型', args: { showInstrumentType: true } };
export const DefaultInstrumentType: Story = { name: '使用默认仪器类型', args: { showInstrumentType: false } };
