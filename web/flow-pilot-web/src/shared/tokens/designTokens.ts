// Values from DESIGN.md. Dimensions are in CSS pixels and durations in milliseconds.
const brand = { primary: '#4600B9', onPrimary: '#FFFFFF' } as const;
const darkAccent = '#C5A4FF';

export const colors = {
  brand,
  light: {
    accent: brand.primary,
    accentHover: '#390096',
    accentPressed: '#2C0075',
    onAccent: brand.onPrimary,
    accentSurface: '#F5F1FC',
    accentBorder: '#9B7ED6',
    focus: brand.primary,
    canvas: '#F2F3F6',
    chrome: '#E5EAF0',
    surface: '#FFFFFF',
    surfaceSubtle: '#F5F7FA',
    border: '#D8DCE4',
    borderStrong: '#8492A6',
    onSurface: '#20242D',
    textSecondary: '#596273',
    status: {
      neutral: '#626C7C',
      information: '#2563A6',
      positive: '#237A57',
      caution: '#9B5400',
      negative: '#B42318',
      critical: '#991B1B',
    },
    statusSurface: {
      neutral: '#EEF1F6',
      information: '#E8F1FA',
      positive: '#E7F5EE',
      caution: '#FDF3E3',
      negative: '#FDECEC',
      critical: '#FBE5E5',
    },
  },
  dark: {
    accent: darkAccent,
    accentHover: '#C5ADFF',
    accentPressed: '#A481E8',
    onAccent: '#201333',
    accentSurface: '#3A2859',
    accentBorder: '#8060B8',
    focus: darkAccent,
    canvas: '#18191E',
    chrome: '#252A31',
    surface: '#202127',
    surfaceSubtle: '#292E36',
    border: '#41434D',
    borderStrong: '#728096',
    onSurface: '#F0F0F5',
    textSecondary: '#A9AFBD',
    status: {
      neutral: '#AAB7C8',
      information: '#7CB7F5',
      positive: '#70D4A2',
      caution: '#FFD180',
      negative: '#FF9189',
      critical: '#FFABA5',
    },
    statusSurface: {
      neutral: '#2B303A',
      information: '#1D2F45',
      positive: '#1B352A',
      caution: '#3D2E16',
      negative: '#3F2223',
      critical: '#451F20',
    },
  },
  series: {
    teal: '#167C80',
    amber: '#C47518',
    blue: '#3971C1',
    violet: '#8057B8',
    rose: '#C24170',
    slate: '#64748B',
  },
} as const;

const fontFamily = '"Noto Sans SC Variable", system-ui, "Segoe UI", "Microsoft YaHei UI", "PingFang SC", "Noto Sans CJK SC", sans-serif';
const fontFeatureSettings = '"tnum", "lnum"';

export const typography = {
  fontFamily,
  workspaceHeading: { fontFamily, fontSize: 20, fontWeight: 600, lineHeight: '28px' },
  sectionHeading: { fontFamily, fontSize: 16, fontWeight: 600, lineHeight: '24px' },
  panelHeading: { fontFamily, fontSize: 14, fontWeight: 600, lineHeight: '20px' },
  bodyMd: { fontFamily, fontSize: 13, fontWeight: 400, lineHeight: '20px' },
  bodySm: { fontFamily, fontSize: 12, fontWeight: 400, lineHeight: '18px' },
  bodyComfortable: { fontFamily, fontSize: 14, fontWeight: 400, lineHeight: '20px' },
  labelMd: { fontFamily, fontSize: 13, fontWeight: 500, lineHeight: '18px' },
  labelSm: { fontFamily, fontSize: 12, fontWeight: 500, lineHeight: '16px' },
  tableCell: { fontFamily, fontSize: 12, fontWeight: 400, lineHeight: '18px', fontFeatureSettings },
  scientificNumber: { fontFamily, fontSize: 13, fontWeight: 400, lineHeight: '18px', fontFeatureSettings },
  chartLabel: { fontFamily, fontSize: 12, fontWeight: 400, lineHeight: '16px', fontFeatureSettings },
  code: { fontFamily: '"Cascadia Mono", Consolas, monospace', fontSize: 12, fontWeight: 400, lineHeight: '18px' },
} as const;

export const radii = { none: 0, panel: 2, sm: 4, menu: 6, dialog: 8 } as const;

export const spacing = {
  xxs: 2,
  xs: 4,
  sm: 8,
  md: 12,
  lg: 16,
  xl: 24,
  xxl: 32,
  border: 1,
  focusRing: 2,
  focusOffset: 2,
  panelPadding: 12,
  workspacePadding: 16,
  dialogPadding: 24,
  shell: {
    activityBar: 48,
    sidebarExpanded: 196,
    menuBar: 32,
    globalToolbar: 34,
    workspaceToolbar: 40,
    statusBar: 25,
    documentTabStrip: 36,
    muiTabMin: 34,
    navigationWidth: 240,
    inspectorWidth: 320,
    bottomPanelHeight: 200,
    splitterLine: 1,
    splitterHitArea: 8,
  },
  density: {
    compact: { control: 26, gridRow: 24, gridHeader: 26, treeRow: 24, menuItem: 26, panelHeader: 26, formGap: 6, labelGap: 3, fieldGap: 10, cardPadding: 12, icon: 16 },
    standard: { control: 30, gridRow: 28, gridHeader: 30, treeRow: 28, menuItem: 30, panelHeader: 30, formGap: 8, labelGap: 4, fieldGap: 14, cardPadding: 16, icon: 16 },
    comfortable: { control: 36, gridRow: 36, gridHeader: 36, treeRow: 34, menuItem: 36, panelHeader: 34, formGap: 12, labelGap: 6, fieldGap: 16, cardPadding: 20, icon: 18 },
  },
  icons: { activity: 20, toolbar: 16, tab: 14 },
  documentTab: {
    minWidth: 96,
    maxWidth: 216,
    pinnedMaxWidth: 156,
    scrollButtonWidth: 26,
    fadeWidth: 18,
    menuButtonHeight: 26,
    iconButtonSize: 22,
  },
  chart: { line: 1.5, selectedLine: 2.5, gridLine: 1, marker: 4 },
} as const;

export type DensityMode = keyof typeof spacing.density;

export const motion = {
  stateChange: { duration: 100, delay: 0, timingFunction: 'ease-out' },
  surfaceEnter: { duration: 150, delay: 0, timingFunction: 'ease-out' },
  surfaceExit: { duration: 100, delay: 0, timingFunction: 'ease-in' },
  workspaceSwitch: { duration: 0, delay: 0, timingFunction: 'linear' },
  spectrumUpdate: { duration: 0, delay: 0, timingFunction: 'linear' },
  panelResize: { duration: 0, delay: 0, timingFunction: 'linear' },
} as const;
