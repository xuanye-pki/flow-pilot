---
version: alpha
name: Flow Pilot
description: "Precision Scientific Workbench — UV-Vis 科学分析、测量与工作流编排的桌面式专业工作台。"
colors:
  primary: "#4600B9"
  on-primary: "#FFFFFF"
  light:
    accent: "#4600B9"
    accent-hover: "#390096"
    accent-pressed: "#2C0075"
    on-accent: "#FFFFFF"
    accent-surface: "#EEE7FA"
    accent-border: "#DED0F5"
    focus: "#4600B9"
    canvas: "#F2F3F6"
    chrome: "#E5EAF0"
    surface: "#FFFFFF"
    surface-subtle: "#F5F7FA"
    border: "#D8DCE4"
    border-strong: "#8492A6"
    on-surface: "#20242D"
    text-secondary: "#626C7C"
    status-neutral: "#626C7C"
    status-information: "#2563A6"
    status-positive: "#237A57"
    status-caution: "#9B5400"
    status-negative: "#B42318"
    status-critical: "#991B1B"
  dark:
    accent: "#C5A4FF"
    accent-hover: "#C5ADFF"
    accent-pressed: "#A481E8"
    on-accent: "#201333"
    accent-surface: "#3A2859"
    accent-border: "#8060B8"
    focus: "#C5A4FF"
    canvas: "#18191E"
    chrome: "#252A31"
    surface: "#202127"
    surface-subtle: "#292E36"
    border: "#41434D"
    border-strong: "#728096"
    on-surface: "#F0F0F5"
    text-secondary: "#A9AFBD"
    status-neutral: "#AAB7C8"
    status-information: "#7CB7F5"
    status-positive: "#70D4A2"
    status-caution: "#FFD180"
    status-negative: "#FF9189"
    status-critical: "#FFABA5"
  series:
    teal: "#167C80"
    amber: "#C47518"
    blue: "#3971C1"
    violet: "#8057B8"
    rose: "#C24170"
    slate: "#64748B"
typography:
  workspace-heading:
    fontFamily: "'Noto Sans SC Variable', system-ui,Segoe UI, Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC, system-ui, sans-serif"
    fontSize: 20px
    fontWeight: 600
    lineHeight: 28px
  section-heading:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 16px
    fontWeight: 600
    lineHeight: 24px
  panel-heading:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 14px
    fontWeight: 600
    lineHeight: 20px
  body-md:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 13px
    fontWeight: 400
    lineHeight: 20px
  body-sm:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 12px
    fontWeight: 400
    lineHeight: 18px
  body-comfortable:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 14px
    fontWeight: 400
    lineHeight: 20px
  label-md:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 13px
    fontWeight: 500
    lineHeight: 18px
  label-sm:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 12px
    fontWeight: 500
    lineHeight: 16px
  table-cell:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 12px
    fontWeight: 400
    lineHeight: 18px
    fontFeature: '"tnum", "lnum"'
  scientific-number:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 13px
    fontWeight: 400
    lineHeight: 18px
    fontFeature: '"tnum", "lnum"'
  chart-label:
    fontFamily: "{typography.workspace-heading.fontFamily}"
    fontSize: 12px
    fontWeight: 400
    lineHeight: 16px
    fontFeature: '"tnum", "lnum"'
  code:
    fontFamily: "Cascadia Mono, Consolas, monospace"
    fontSize: 12px
    fontWeight: 400
    lineHeight: 18px
rounded:
  none: 0px
  panel: 2px
  sm: 4px
  menu: 6px
  dialog: 8px
spacing:
  xxs: 2px
  xs: 4px
  sm: 8px
  md: 12px
  lg: 16px
  xl: 24px
  xxl: 32px
  border: 1px
  focus-ring: 2px
  focus-offset: 2px
  panel-padding: 12px
  workspace-padding: 16px
  dialog-padding: 24px
  shell:
    activity-bar: 48px
    menu-bar: 32px
    global-toolbar: 34px
    workspace-toolbar: 40px
    status-bar: 25px
    document-tab-strip: 36px
    mui-tab-min: 34px
    navigation-width: 240px
    inspector-width: 320px
    bottom-panel-height: 200px
    splitter-line: 1px
    splitter-hit-area: 8px
  density:
    compact:
      control: 26px
      grid-row: 24px
      grid-header: 26px
      tree-row: 24px
      menu-item: 26px
      panel-header: 26px
      form-gap: 6px
      icon: 16px
    standard:
      control: 30px
      grid-row: 28px
      grid-header: 30px
      tree-row: 28px
      menu-item: 30px
      panel-header: 30px
      form-gap: 8px
      icon: 16px
    comfortable:
      control: 36px
      grid-row: 36px
      grid-header: 36px
      tree-row: 34px
      menu-item: 36px
      panel-header: 34px
      form-gap: 12px
      icon: 18px
  icons:
    activity: 22px
    toolbar: 16px
    tab: 14px
  chart:
    line: 1.5px
    selected-line: 2.5px
    grid-line: 1px
    marker: 4px
motion:
  state-change:
    duration: 100ms
    delay: 0ms
    timingFunction: ease-out
  surface-enter:
    duration: 150ms
    delay: 0ms
    timingFunction: ease-out
  surface-exit:
    duration: 100ms
    delay: 0ms
    timingFunction: ease-in
  workspace-switch:
    duration: 0ms
    delay: 0ms
    timingFunction: linear
  spectrum-update:
    duration: 0ms
    delay: 0ms
    timingFunction: linear
  panel-resize:
    duration: 0ms
    delay: 0ms
    timingFunction: linear
components:
  button-primary:
    backgroundColor: "{colors.light.accent}"
    textColor: "{colors.light.on-accent}"
    typography: "{typography.label-md}"
    rounded: "{rounded.sm}"
    height: "{spacing.density.standard.control}"
    padding: "{spacing.md}"
  button-primary-hover:
    backgroundColor: "{colors.light.accent-hover}"
    textColor: "{colors.light.on-accent}"
  button-primary-dark:
    backgroundColor: "{colors.dark.accent}"
    textColor: "{colors.dark.on-accent}"
    typography: "{typography.label-md}"
    rounded: "{rounded.sm}"
    height: "{spacing.density.standard.control}"
    padding: "{spacing.md}"
  button-primary-dark-hover:
    backgroundColor: "{colors.dark.accent-hover}"
    textColor: "{colors.dark.on-accent}"
  button-secondary:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    typography: "{typography.label-md}"
    rounded: "{rounded.sm}"
    height: "{spacing.density.standard.control}"
  input-field:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    typography: "{typography.body-md}"
    rounded: "{rounded.sm}"
    height: "{spacing.density.standard.control}"
  input-field-compact:
    height: "{spacing.density.compact.control}"
    typography: "{typography.body-sm}"
  activity-bar:
    backgroundColor: "{colors.light.chrome}"
    textColor: "{colors.light.on-surface}"
    width: "{spacing.shell.activity-bar}"
  activity-selected:
    backgroundColor: "{colors.light.accent-surface}"
    textColor: "{colors.light.accent}"
    rounded: "{rounded.sm}"
    size: "{spacing.icons.activity}"
  navigation-panel:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    width: "{spacing.shell.navigation-width}"
  document-tab:
    backgroundColor: "{colors.light.chrome}"
    textColor: "{colors.light.on-surface}"
    typography: "{typography.label-md}"
    height: "{spacing.shell.document-tab-strip}"
    rounded: "{rounded.none}"
  document-tab-active:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
  document-tab-active-dark:
    backgroundColor: "{colors.dark.surface}"
    textColor: "{colors.dark.on-surface}"
  workspace-panel:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    rounded: "{rounded.none}"
    padding: "{spacing.panel-padding}"
  workspace-panel-dark:
    backgroundColor: "{colors.dark.surface}"
    textColor: "{colors.dark.on-surface}"
    rounded: "{rounded.none}"
    padding: "{spacing.panel-padding}"
  inspector:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    width: "{spacing.shell.inspector-width}"
    padding: "{spacing.panel-padding}"
  method-library:
    folders: 244px
    inspector: 310px
    grid-row: 48px
    grid-row-compact: 42px
    breadcrumb: 28px
  grid-header:
    backgroundColor: "{colors.light.canvas}"
    textColor: "{colors.light.on-surface}"
    typography: "{typography.label-sm}"
    height: "{spacing.density.standard.grid-header}"
  grid-row:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    typography: "{typography.table-cell}"
    height: "{spacing.density.standard.grid-row}"
  grid-row-selected:
    backgroundColor: "{colors.light.accent-surface}"
    textColor: "{colors.light.on-surface}"
  grid-row-selected-dark:
    backgroundColor: "{colors.dark.accent-surface}"
    textColor: "{colors.dark.on-surface}"
  grid-row-compact:
    height: "{spacing.density.compact.grid-row}"
  grid-header-compact:
    height: "{spacing.density.compact.grid-header}"
  status-bar:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.text-secondary}"
    typography: "{typography.body-sm}"
    height: "{spacing.shell.status-bar}"
  status-caution:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.status-caution}"
    typography: "{typography.label-sm}"
  status-caution-dark:
    backgroundColor: "{colors.dark.surface}"
    textColor: "{colors.dark.status-caution}"
    typography: "{typography.label-sm}"
  status-negative:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.status-negative}"
    typography: "{typography.label-sm}"
  status-positive:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.status-positive}"
    typography: "{typography.label-sm}"
  menu:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    rounded: "{rounded.menu}"
    padding: "{spacing.xs}"
  dialog:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    rounded: "{rounded.dialog}"
    padding: "{spacing.dialog-padding}"
  spectrum-plot:
    backgroundColor: "{colors.light.surface}"
    textColor: "{colors.light.on-surface}"
    typography: "{typography.chart-label}"
  spectrum-plot-dark:
    backgroundColor: "{colors.dark.surface}"
    textColor: "{colors.dark.on-surface}"
    typography: "{typography.chart-label}"
---

# Flow Pilot — DESIGN.md

## Overview

**Precision Scientific Workbench** 面向 UV-Vis 分析人员和方法开发人员，采用紧凑、清晰的桌面式视觉。界面优先保留科学数据、仪器状态、参数配置与证据的工作面积。

### Design authority

YAML 维护设计 Token，正文说明应用场景。品牌主色见 [UI-01 决策](../../docs/architecture/13-frontend-workbench.md#ui-01-决策)。其余具体 Token、尺寸、动效和文案用作实施候选，验收后再冻结。

导航、布局行为、命令入口和状态语义见[工作台交互](../../docs/architecture/13-frontend-workbench.md#导航与工作区)，会话、命令路由和数据权威见[前端工作台架构](../../docs/architecture/13-frontend-workbench.md)，候选验收场景见[前端验收参考](../../docs/architecture/04-verification-and-release.md#前端候选验收场景)。

## Colors

### Palette and theme modes

主色 `colors.primary` 是唯一已确认的品牌色。Light 默认使用深紫作为交互强调；Dark 使用独立浅紫，保留深紫品牌身份。Light 为默认模式，Dark / System 为设计方向；System 跟随操作系统解析有效主题。不要通过整体反相生成暗色主题。

| 角色 | 使用规则 |
| --- | --- |
| Brand | 品牌识别。 |
| Interaction accent | 主命令、选择、活动 Tab 指示和焦点。 |
| Canvas | 应用工作背景。 |
| Surface | 编辑区、图表、表格和检查器。 |
| Chrome | 外围工具栏、导航和非活动 Tab。 |
| Text / Secondary text | 主要内容使用 `on-surface`，次要说明及观察时间可使用 `text-secondary`。 |
| Border | 普通区域分隔，重要交互边界使用对比度足够的标识。 |

Canvas、Surface、Text、Border、Accent、Caution 和前三个科学系列色吸收了 UI-02 原型配色。浅色中性状态文字在候选 Canvas 上采用更高对比度的文字色。Dark 主按钮将 `on-accent` 映射至 MUI `contrastText`。非活动 Tab 在 Light Chrome 上使用主要文字色，活动 Tab 另有背景和指示线。

### Semantic status palette

按主题使用 `status-*` Token。Neutral 用于中性信息，Information 用于进展和提示，Positive 用于已确认的成功或通过，Caution 用于等待和需关注事项，Negative 用于明确的失败或负面判定，Critical 用于已确认的重大风险或阻断。状态同时使用图标、文字和语义色。紫色保留给交互强调。具体状态维度、证据和提示位置见[状态与恢复](../../docs/architecture/13-frontend-workbench.md#状态与恢复)。

### Scientific series palette

光谱前三色采用 UI-02 `teal / amber / blue`，后三色采用 UI-01 的 violet / rose / slate 候选。系列样式绑定稳定的系列身份，不因隐藏、排序、筛选或文档切换漂移。以颜色 + 线型 + 标签/图例联合区分，重叠光谱优先增强线型或高亮，不以状态颜色表示曲线含义。系列色只用于图形标识，普通文字使用文字 Token；暗色多系列及非文本对比度需实测，必要时另设同身份的 Dark 变体，不直接套用文字对比结论。

### Theme adapters

Primitive → Semantic (theme mode) → Component (density) → MUI / AG Grid / ECharts / React Flow / Layout adapter。实际映射时按当前 mode 解析 `colors.light.*` 或 `colors.dark.*`；YAML 中没有暗色专用组件条目的，继承其几何尺寸并替换对应语义色，不继承浅色字面色值。报告与打印使用独立正式输出样式，不随工作台主题变化。

WCAG 2.2 AA 为验收目标。普通文字至少 4.5:1，大字号文字至少 3:1；焦点、关键非文本标识、控件边界和状态还应核验适用的对比度要求。普通弱边框仅用作分隔；交互边界不足时使用更强的边框或其他可辨识提示。不要使用低对比度灰字呈现重要科学数据。

## Typography

优先使用 YAML 中的本地字体回退链。用字重、层级和分隔建立信息结构。表格字级沿用 UI-02 候选，按实际密度和可读性验证。

科学数值采用等宽数字特性（`tabular-nums lining-nums` 或等价 font feature）和右对齐；同列小数位按专业显示规则统一。长资源 ID 可截断显示但可查看、复制完整值；不能截断科学值的有效信息而没有详情入口。数值、时间与单位不应无必要使用全大写或装饰性字间距。正文优先 regular、标题 semibold、动作 medium；避免过多字重和多套字体。

显示精度与科学精度分离；`0`、缺失、未计算、无效值不能用相同文本表示。科学计算、阈值和实际输入不以已舍入 UI 字符串为依据。正式报告的字体与精度契约独立。

## Layout

### Application shell

外壳流式占满可用视口，必要时在局部区域滚动。下图说明颜色和分隔应用于哪些区域。面板优先级和工作区布局见[导航与工作区](../../docs/architecture/13-frontend-workbench.md#导航与工作区)。

```text
┌─────────────────────────────────────────────────────────────────┐
│ Title bar / product identity / application utilities            │
├─────────────────────────────────────────────────────────────────┤
│ Menu bar / global commands                                      │
├────────┬────────────────┬───────────────────────────────────────┤
│Activity│ Navigation     │ Document tabs                         │
│ bar    │ Explorer       ├───────────────────────────────────────┤
│        │                │ Workspace command bar                 │
│        │                ├─────────────────────┬─────────────────┤
│        │                │ Primary workspace   │ Inspector       │
│        │                │                     │                 │
│        │                ├─────────────────────┤                 │
│        │                │ Optional tools      │                 │
├────────┴────────────────┴─────────────────────┴─────────────────┤
│ Status bar / connectivity / attention                           │
└─────────────────────────────────────────────────────────────────┘
```

### Density and geometry

以 `spacing` Token 统一面板间距、分隔线和命中区。密度与主题独立，默认 Standard，通过 `spacing.density.*` 切换。Comfortable 随场景验证。自定义 Tab 栏和 MUI Tab 最小高度分别使用 `document-tab-strip` 和 `mui-tab-min`。第三方控件的实际尺寸、焦点与命中区域由浏览器验收。

## Elevation & Depth

以扁平的 Panel-oriented 结构构建层级：Canvas → Chrome / Surface → Overlay。普通面板通过 1px 边框、标题条、背景差异、布局间隔区分。Button 默认无 elevation；不为每个区域设置阴影，不在 Panel 内再嵌套多层浮动卡片。

菜单、Tooltip、Popover 和 Modal 使用有限阴影区别于工作区，保持浮层边界及层级清楚。MUI Paper 在暗色模式不得自动叠加改变已指定 Surface 的装饰性渐变。具体 shadow 数值采用待验证的 MUI Overlay 实现，不将尚无原型依据的阴影值冻结为 Token。

## Shapes

形状接近工程软件的直角结构：Docked panel、Tab strip、Canvas 边界用 0–2px；普通 Button、Input、局部控件 4px；Menu 6px；Dialog 8px。状态标识优先紧凑图标和文本，Chip 仅用于明确标签、筛选或需强调的独立状态，避免所有单元格变成胶囊。

统一线性图标；Activity 约 22px、Toolbar 16px、Tab 14px。图标配文字或 Tooltip，图标按钮必须具备可访问名称。优先复用既有产品图标库，具体图标包尚待确认；不以 emoji 或多套图标风格替代产品图标。Focus Ring 默认 2px，适当 offset，并避免被 Panel overflow 裁切。

## Motion & Micro-interaction

按 `motion` Token 为局部状态与浮层提供反馈。拖动 Splitter 实时响应，文档切换和科学曲线更新保持即时。响应 `prefers-reduced-motion`，取消非必要转场并保留状态、告警和数据更新。进行中动效随实际请求阶段变化。

## Voice & Content Strategy

文案精确、平静、专业，避免营销语气、感叹号、拟人化系统提示及模糊的成功宣告。英文控件使用 sentence case，资源标题、ID 与领域专名保留其规范大小写；中文使用清晰动作与对象。以下术语翻译和格式为本稿实施候选，待 i18n 审查后统一，不改变领域概念。

| Canonical term          | 中文呈现                                  | 禁止混用                               |
| ----------------------- | ----------------------------------------- | -------------------------------------- |
| Workspace               | 工作空间                                  | 不等同 Document 或 Route               |
| Measurement task        | 测量任务                                  | 不新增平行 MeasurementSession 领域实体 |
| Acquisition             | 采集记录 / 实际采集                       | 不等同 Task 或样品行                   |
| Method snapshot         | 方法快照                                  | 不等同当前可编辑方法                   |
| Sample table / Row      | 样品表 / 样品行                           | Row 不等同物理 Sample                  |
| Artifact                | 科学数据制品（候选译名）                  | 不等同当前输出槽                       |
| Preview / Formal result | 预览 / 正式结果                           | 不用同一成功标签                       |
| Current output / Stale  | 当前输出 / 已失效或待核验（按实际有效性） | 不暗示删除历史结果                     |
| Unknown / Failed        | 结果未知 / 失败                           | 不互换                                 |

动作使用具体动词短语：`Save draft`、`Publish method`、`Start acquisition`、`Request pause`、`Check operation status`、`Reset layout`；不将它们都命名为 Save/OK/Submit。只有领域 Owner 已确认暂停才显示 `Paused`。确认对话框应说明目标资源、操作后果和必要证据；取消对话框不等于取消任务。

空状态说明该区域应有什么以及可执行的下一步（例如“未打开测量任务。请选择导航中的任务。”）。加载状态说明对象。错误信息包含失败的请求、原因（如果已知）和合法下一步。对可能已受理的请求超时，显示“请求结果未知，核对原操作状态”，而不是“扫描失败，请重试”。未知服务端枚举保留实际码，不静默转换为 Ready 或 Failed。

科学数值在固定字段中使用单位标签（如 `Wavelength (nm)`）；独立数值显示单位前保留空格（如 `260 nm`）。保留原有科学量纲和语义。没有数据的表格可用 `—`，但需通过提示或独立状态区分 Missing、Pending、Absent、Invalid 与 Not evaluated；不能以 0 替代。时间表格候选 `YYYY-MM-DD HH:mm:ss`，跨时区及审计详情显示明确时区；相对时间仅用于辅助展示，真实时间可查看。显示精度、日期格式、语言和地区设置不能改变已保存的实际科学值与审计事实。

## Components

### Foundation and command controls

通过 MUI `createTheme`、`styleOverrides` 与 `defaultProps` 应用产品 Token。简单控件直接使用 MUI。专业表格、光谱、画布和状态控件在各自适配层遵循同一套主题。现有 MUI 主题见 [theme.ts](src/app/theme.ts)，候选 Token 随切片逐步映射。

| Component             | 使用规则                                                                    |
| --------------------- | --------------------------------------------------------------------------- |
| Primary button        | 当前上下文最重要的可用命令；品牌交互色，文字清晰，无阴影                    |
| Secondary button      | 中性描边/文字；与主操作区分                                                 |
| Toolbar / icon button | 高频操作，16px 图标、可访问名称、焦点与 Tooltip                             |
| Danger action         | 仅用于明确的破坏性或高风险操作，按专业确认/授权；不能用普通红色替代安全资格 |
| Input field           | outlined、稳定标签、单位、帮助/错误；只读与禁用不同；数值由专业编辑器校验   |
| Checkbox / Radio      | 使用标准焦点与选中状态；选择不等同业务准入，保留半选/禁用含义               |
| Menu / Tooltip        | 紧凑、可键盘操作；Tooltip 补充命令解释和禁用原因，不承担唯一关键标签        |
| Dialog                | Save / Discard / Cancel 等明确后果，焦点约束及恢复；不拦截无关长期任务      |
| Status indicator      | Icon + label + semantic tone；共享组件不硬编码各 BC 枚举                    |

命令的位置、焦点与禁用原因见[命令的呈现](../../docs/architecture/13-frontend-workbench.md#命令的呈现)。

### Forms

- 统一从 `src/shared/ui/form` 引入表单组件。字段只有一个 `FormField` 实现，普通控件、科学量输入与 React Hook Form 适配器共享标签、必填标记、反馈和可访问性关联。`FormLayout` 只负责布局。
- 普通字段使用上置、左对齐的固定标签（label-sm），必填星号紧随标签。标签间距使用 labelGap。单行输入、下拉和分段按钮使用同一密度的 control 高度。多行输入按内容扩展。表格单元格和工具栏可由列头或可访问名称标识。
- MUI TextField 与共享 FormField 使用同一主题的 FormLabel、OutlinedInput 和 FormHelperText。错误使用 negative 标签和边框，聚焦时保留错误色。字段错误消息放在控件下方，带图标并通过 aria-describedby 关联。保留原始输入和各字段的校验时机。
- 单个布尔值用复选框或开关。互斥且能在一行完整显示的 2–4 个短选项用 FormSegmented。光度模式的五个短符号允许使用 compactSymbols。已批准例外：Smooth 与 Derivative 的 7 项离散窗口宽度（5/9/13/19/25/37/49）可通过 FormSegmented 的显式 allowNumericWindowPresets 属性渲染为 7 段紧凑数字按钮，窄容器下自动压缩字距并允许换行以避免溢出。超过对应上限时自动转为下拉。
- 长文本、目录或设备提供的可变列表、单位、窄栏、表格和工具栏筛选使用下拉。需要检索的列表用 SearchSelect。需同时比较完整长文本时可用纵向单选组。已有值、禁用项和单位不得因布局切换而改变。

### Document tabs

活动 Tab 组合背景、指示线和选中状态，未保存标记保持可辨识。关闭按钮的焦点和命中区与切换 Tab 的区域独立。

### Sample table — AG Grid Community

表头、行高、字体和选择状态使用 Grid Token。可编辑、只读、缺失和错误提供可辨识的文字、图标或辅助说明。采用 `readOnlyEdit` 和编辑请求交给编辑控制器处理，数据身份和写入约束见[技术选型与引入条件](../../docs/architecture/13-frontend-workbench.md#技术选型与引入条件)。区域选择、矩阵粘贴、Fill Handle、高级分组及 Excel 导出按需求核验实际版本和授权。

### Spectrum — ECharts

坐标轴标明实际信号和单位，时间扫描使用实际时间坐标。线宽、选中线宽和标签字级使用图表 Token。数据缺口保持断开或明确标记，更新采用实际采点。为预览和合成谱标注来源，多谱显示遵循[科学系列配色](#scientific-series-palette)。

### Method library

方法库以 Spectrum UV 的 MethodsExplorer 为布局基准。目录栏宽 200–340px，检查器宽 260–440px，中栏至少 380px。两侧标题跟随中栏工具条实际高度。路径、筛选重置与计数共用一行。默认表格按目录子树查询，收藏列居左，操作列固定在右。名称和修改信息使用双行行高，类型和状态使用紧凑标签，版本列为发布版与草稿版留出空间。方法库仅使用表格视图，目录管理集中于左栏。检查器采用纵向键值行和固定的打开、克隆操作区。仅展示服务端返回的状态。方法库面板标题、表头和新建主按钮使用英文标题式大小写。

方法状态沿用 Spectrum UV 的 Draft、Unlocked、Locked、Reviewed、Approved，使用图标、文字和语义色描边。发布版本独立展示。服务端未提供受控状态时，工作草稿显示 Draft，其他状态筛选禁用。未登录的收藏仅在当前标签页内保留，不能写入个人收藏。拖放到有效目录后直接按库版本移动，成功提示提供撤销。移动与撤销提示沿用 Spectrum UV WorkbenchToast，底部居中，使用成功色浅底、3px 左边框、16px 图标、24px 描边操作按钮和关闭按钮。有操作时显示 5.2 秒，无操作时显示 3.6 秒，悬停或聚焦时暂停。展开或选中目录使用打开的文件夹图标。检查器底部两列等宽，打开按钮使用选择背景、强调文字和选择边框。

拖拽方法时，指针右下方显示 Method 标签和单行方法名，预览最大宽度 260px。原目录降至 45% 不透明度。可接收目录使用选择背景、强调色 2px 内描边、打开图标和 Drop 徽标。移动成功后显示 2.6 秒的成功色内描边、勾选文件夹、增量徽标与总数，独立于 Toast 计时。成功脉冲持续 800ms，徽标弹入持续 320ms，减少动态效果时停用动画。

### Method inspector

采用紧凑纵向表单，单位靠近字段，只读或冲突字段在原位置说明原因。保存和冲突反馈放在对应编辑器。

### Workflow canvas and monitor — React Flow

使用线型或标签区分控制流和数据绑定。节点选择环用交互强调色，运行状态使用独立图标、标签和语义色。

## Do's and Don'ts

- 用紧凑的中性面板、标题和分隔线，把主要面积留给数据、图形和操作。避免展示型大区块、装饰渐变和层层嵌套的卡片。
- 为状态、选择、焦点、只读和错误提供非颜色线索。共享状态控件按专业显示模型渲染。
- 修改 Token 时同步适配层，按[候选验收场景](../../docs/architecture/04-verification-and-release.md#前端候选验收场景)记录浏览器实测结果。

文件结构采用 [Google DESIGN.md alpha 格式](https://github.com/google-labs-code/design.md/blob/main/docs/spec.md)。
