# 方法数据处理与 Equation 配置界面同步方案（`spectrum-uv` → `flow-pilot`）

## 1. 背景与目标

- **目标项目**：`.`（仓库根目录）
- **参考基准**：`../spectrum-uv`（与当前仓库同级的参考项目目录）
- **目标**：将 `flow-pilot` 方法编辑中的数据处理配置界面（尤其是 `Equation` 行内编辑与展开式 `Equation Studio` 弹窗）同步至与 `spectrum-uv` 一致；对受 `flow-pilot` 架构/科学数据完整性约束而不合理直接照搬的地方，保留受控差异并明确替代方案。
- **执行约束（来自 `flow-pilot` 仓库规范）**：
  - Server 拥有业务校验、科学计算与正式结果权威性；前端不得伪造计算结果或使用合成假数据混淆真实测量。
  - `MethodSpectrumReference` 采用不可变封存引用（`AcquisitionId` / `ArtifactId` / `FormatId` / `ContentSha256`），不得弱化为可变名称或内置模拟谱。
  - **统一从 `web/flow-pilot-web/src/shared/ui/form` 引入表单控件**（已包含 `FormTextField`、`FormField`、`FormSegmented`、`FormSwitchRow`、`FormSelect`、`FormInput`、`FormNumberInput`、`FormSectionCard`、`FormCardGrid`、`FormGrid`、`FormRow`、`FormSection`）；按 `0f77a5d` 规范，**不要直接使用 MUI `TextField`**。
  - 遵循最新 `web/flow-pilot-web/DESIGN.md`（`### Forms`）：互斥短选项 **2–4 项**才用 `FormSegmented`（仅光度模式五个短符号允许 `compactSymbols`），超过上限组件会自动回退为 `FormSelect` 下拉；**已批准例外**：`Smooth` / `Derivative` 的 7 项离散窗口宽度（`5/9/13/19/25/37/49`）按 `spectrum-uv` 破例渲染为 7 段按钮（需同步更新 `DESIGN.md` 与 `FormSegmented` 显式豁免开关）。
  - 遵循 `web/flow-pilot-web/AGENTS.md`：使用 MUI 原生控件 + 共享 token；遵循 **Minimal Interface Copy**（无装饰性副标题、无重复 placeholder、仅在硬性单位/范围约束或不可逆操作时提供 helper text、超过 10 词的领域说明放入 `?` Tooltip/Popover）。
  - 变更前保持 `git status --short` 干净并按切片推进；避免无关大重构。

> **基线快照**：本文已同步至远端提交 `248bf92`（`Implement method library baseline and PostgreSQL schema reset`），并纳入 `0f77a5d`（共享 `FormField` / `FormTextField` / `FormSegmented` 上限）、`a2340b6`（`Step name` 仅限 Equation）、`317f584`（停止支持 Lambda 45）及 `7d3e500`/`248bf92`（方法库基线与 PostgreSQL 迁移重置）的影响。

---

## 2. 核心文件对照

| 职责 | `spectrum-uv` 参考路径 | `flow-pilot` 对应路径 |
| --- | --- | --- |
| 处理链主界面 & Pipeline Rail | `src/components/workbench/sections/ProcessingStudioSection.tsx` | `web/flow-pilot-web/src/features/methods/processing/ProcessingChainSection.tsx` |
| 非 Equation 步骤参数 | `src/components/workbench/processing/ProcessingStepParams.tsx` | `web/flow-pilot-web/src/features/methods/processing/ProcessingChainSection.tsx`（建议后续拆出 `ProcessingStepParams.tsx`） |
| Equation 行内编辑器 & Studio 弹窗 | `src/components/workbench/processing/EquationEditor.tsx` | 行内：`web/flow-pilot-web/src/features/methods/processing/EquationFormulaFields.tsx`、`EquationInputFields.tsx`、`EquationOperandEditor.tsx`、`EquationFunctionPicker.tsx`、`equationFunctionInsertion.ts`、`equationOperandCompletion.ts`<br>Studio：`web/flow-pilot-web/src/features/methods/processing/EquationTextDialog.tsx` |
| 预览面板 | `src/components/workbench/processing/ProcessingPreviewPane.tsx` | `web/flow-pilot-web/src/features/methods/processing/EquationPreviewPane.tsx`、`EquationFormulaCheck.tsx`、`EquationSpectrumPreview.tsx`、`RecordedSpectrumPreview.tsx` |
| 参考谱选择弹窗 | `src/components/workbench/processing/ReferenceSpectrumDialog.tsx` | `web/flow-pilot-web/src/features/methods/processing/ProcessingReferenceField.tsx`（当前为行内下拉） |
| 前端步骤矩阵与校验/工具 | `src/schemas/processingSchema.ts`、`src/utils/processingChain.ts`、`src/utils/equationEngine.ts` | `web/flow-pilot-web/src/features/methods/processing/processingChains.ts`、`peakTablePrecision.ts` |
| 挂载入口 | — | `web/flow-pilot-web/src/features/methods/MethodEditorWorkspace.tsx`、`MethodRevisionDocument.tsx` |
| 后端契约与规则 | — | `src/Modules/FlowPilot.Modules.Methods/Contracts/MethodProcessingConfiguration.cs`<br>`src/Modules/FlowPilot.Modules.Methods/Contracts/MethodSpectrumReference.cs`<br>`src/Modules/FlowPilot.Modules.Methods/Contracts/MethodLibraryContracts.cs`<br>`src/Modules/FlowPilot.Modules.Methods/Domain/MethodProcessingRules.cs`<br>`src/Modules/FlowPilot.Modules.ScientificProcessing/Contracts/MethodEquationPreview.cs`<br>`src/Modules/FlowPilot.Modules.ScientificProcessing/Domain/NumericEquationCatalog.cs`<br>`src/Modules/FlowPilot.Modules.ScientificProcessing/Domain/NumericMethodEquation.cs` |
| 生成的 API 类型 | — | `web/flow-pilot-web/contracts/openapi.json`<br>`web/flow-pilot-web/src/infrastructure/http/generated/schema.d.ts` |
| 数据库基线迁移与设计 | — | `src/Hosts/FlowPilot.Server/Persistence/Migrations/0002_methods.sql`（基线已重置为 `0001_server.sql`–`0005_processing.sql`）<br>`docs/architecture/14-method-library.md`<br>`docs/adr/0006-method-configuration-and-publication.md`<br>`docs/adr/0007-server-database-baseline.md` |

---

## 3. 差异明细

### 3.1 处理链框架与 Pipeline Rail

两者三栏/两栏响应式布局（RightDock 关闭时 Pipeline \| Step Parameters \| Preview，打开时两栏并 Portal 至 RightDock）与 6 种方法类型的 `pre`/`post` 允许步骤矩阵已经一致。差异如下：

| 维度 | `spectrum-uv` | `flow-pilot` 现状 | 类型 |
| --- | --- | --- | --- |
| Add Step 菜单 | 按 `Spectral Transforms` / `Extraction & Calculation` 分组；`PeakTable` 禁用时显示 `Max 1` 标签 | 扁平列表，无分组标题和 `Max 1` 标记 | 纯 UI |
| 空状态引导 | 空列表展示 `Add first step` 按钮 | 无空状态添加按钮 | 纯 UI |
| 键盘导航 | `listbox`/`option` 支持 `ArrowUp`/`ArrowDown`/`Home`/`End`/`Enter`/`Space` | `<ol>` 内按钮，无方向键漫游焦点 | 纯 UI |
| 拖拽热区 | 整行 `Paper` 可拖拽 | 仅 `GripVertical` 手柄可拖拽 | 纯 UI |
| 单步校验指示 | 每张步骤卡片有红点问题徽标 | 仅顶部 `Alert` 汇总，卡片无状态点 | 纯 UI |
| 单位转化徽标 / 头部上游单位 | 卡片显示单位转换徽标；参数区右上显示当前上游单位（如 `nm · A`） | 未显示 | 纯 UI |
| `Step name` 字段 | 非 Equation 步骤不显示通用 `Step name` | **已对齐（`a2340b6`）**：前后端契约已改为仅 `Equation` 拥有可选 `Name`，非 Equation 步骤已隐藏 `Step name` 输入框并统一用 `processingStepLabel(step)` 展示 | 已完成 |
| `dependsOn` 依赖管理 | 无显式 UI，按公式引用自动推导 | 参数区显式显示 `References to earlier steps` 复选框 | 契约依赖 |
| 删除依赖确认 | 删除被下游引用的 Equation 时弹确认框 | —（待对齐） | 纯 UI |
| 国际化 | `methods:processing.*` i18n | 项目已接入 `i18next` 与 `src/shared/i18n/locales/en-US/methods.json`（`7d51611`），但 `processing/` 目录仍为硬编码英文（后端校验错误为中文） | 规范差异 |

---

### 3.2 非 Equation 处理步骤（9 类）

| 步骤 | `spectrum-uv` 做法 | `flow-pilot` 现状 | 差距类型 |
| --- | --- | --- | --- |
| **Smooth** | `FormSelect` 算法（`BlockAverage`/`Triangular`/`SavitzkyGolay`）；`FormSegmented` 宽度（`5/9/13/19/25/37/49`，7 项）；`FormSwitchRow` `overRange`；Start/End 双列带单位后缀与范围 hint | 宽度用 `FormSelect`；`overRange` 用 `Switch`；Start/End 在 `FormCardGrid` 内，无单位后缀/范围 hint（**已决策**：破例对齐为 7 段按钮，需同步扩充 `DESIGN.md` 与 `FormSegmented` 豁免） | 纯 UI（需 `FormSegmented` 显式豁免） |
| **Derivative** | `FormSegmented` 阶数（`1..4`，4 项）+ `FormSegmented` 宽度（`5..49`，7 项） | 均为 `FormSelect`（**已决策**：阶数用 4 段 `FormSegmented`，宽度破例对齐为 7 段按钮） | 纯 UI（宽度需 `FormSegmented` 显式豁免） |
| **Normalize** | `value` 带 `ctx.yUnit` 与 `0.001 – 100` hint；**`FormSegmented`** `flag`（`MaximumOrdinate`/`AbscissaPoint`）；Start/End 双列或 `abscissaPoint`；**`FormSegmented`** `zeroPoint`（`Off`/`Autozero`/`Manualzero`）；`manualVal` 带单位/hint | 均为 `FormSelect` / 普通数字框，无单位/范围 hint | 纯 UI |
| **Arithmetic** | **8 运算符**（`+ - * /` + **`log` `ln` `sqr` `sqrt`**）；**`FormSegmented`** 操作数来源（`constant`/`spectrum`，一元运算隐藏）；`ReferenceSpectrumDialog` 浏览按钮 | 仅 **4 运算符**（`+ - * /`；后端 `MethodProcessingRules.cs` 同步拦截其他算子），`Reference` 模式限 `+`/`-`；操作数来源为 `FormSelect`；`ProcessingReferenceField` 为行内 `<select>` + 裸 GUID/SHA-256 | UI + 后端契约 + 弹窗数据适配 |
| **Difference** | `ReferenceSpectrumDialog` 浏览按钮；**`FormSegmented`** `autoFactor`（`auto`/`manual`）；`factor`（`0.0001 – 10000`） | 行内 `ProcessingReferenceField`；`FormSelect` `autoFactor` | UI + 弹窗数据适配 |
| **Convert X** | 下拉显示全称（如 `Wavenumber (cm⁻¹)`），按时间/波长过滤；`delta` 带目标单位后缀与 `0.0001 – 10000` hint | 仅显示短符号；无单位后缀/范围 hint | 纯 UI |
| **Convert Y** | 显示 `Upstream ordinate` + `?` 兼容性提示；目标 `['%T','A','K-M','%R','log(1/R)']` 并按 `CONVERT_Y_ALLOWED_FROM[ctx.yUnit]` 禁用不兼容项 | 无上游纵坐标展示、`?` 提示及禁用逻辑；选项缺 **`K-M`**（后端同步不支持 `K-M`） | UI + 后端契约 |
| **Interpolate** | Start/End 双列 + `delta`（`0.01 – 1000`），均带单位后缀与范围 hint | 扁平网格，无单位/范围 hint | 纯 UI |
| **Peak Table** | **双页签（`Detection` \| `Formatting`）**：<br>- `Detection`：按 `ctx.yUnit` 显示单阈值（`thresholdA` `0.00001–10 A` 或 `thresholdT` `0.00001–100 %T`）；Start/End 双列；Checkbox `peaks`/`bases`/`actualDataPoint`；`FormSegmented` `displayType`（`AllPeaks`/`TopX`）+ `topXPeaks`（`1–199`）<br>- `Formatting`：`FormSegmented` 模式（`SignificantFigure`/`DecimalPlace`）+ Select（UI 为 `1–15`，Zod `decimalPlace` 允许 `0–15`） | **单页扁平 + `<fieldset>` Formatting**：<br>- `scanPeakThresholdPairVersion === 1` 的 Scan preProcessChain 同时显示 `thresholdA` + `thresholdT`<br>- 用 `Switch` 表示 `peaks`/`bases`/`refinePosition`（与 `actualDataPoint` **极性相反**）<br>- 无 `AllPeaks`/`TopX` 切换，仅可空 `topCount` 输入框<br>- 精度模式用 `FormSelect`，`xDecimals`/`yDecimals` 为 `0–15`、`xSignificantFigures`/`ySignificantFigures` 为 `1–15` | UI + 阈值与极性约定 |

---

### 3.3 Equation 行内配置面板

| 维度 | `spectrum-uv` (`EquationEditor.tsx` Inline) | `flow-pilot` (`EquationFormulaFields.tsx`) |
| --- | --- | --- |
| 顶层结构 | **3 个 Tab：`Formula` \| `Column` \| `Conditional`** + 右侧 `Expand` 按钮 | **无 Tab**，仅平铺 `EquationFormulaFields` + 打开 Studio 按钮 |
| 身份字段 | `Equation name`（`freeSolo` Autocomplete + 收藏下拉 + 星标/解绑按钮）+ 等宽 `Variable name`（失焦/回车自动调用 `renameEquationReferences` 级联改名并提示影响数量） | `a2340b6` 后行内已独立展示 `Equation name`（仅限 Equation 步骤）+ `Variable name`；仍无收藏 Autocomplete/星标、无级联改名（后端强制 ASCII `[A-Za-z_][A-Za-z0-9_]*`） |
| 收藏锁定 | 关联收藏时锁定编辑，显示 `Detach to customize` 横幅 | 无 |
| 工具栏 | **`Yval` 内联构建器**（Target `[All]/[Sample]/[Blank]/[Control]` + 位置输入或离散波长快捷 chip）、**`Spectrum` 按钮**（多选 `insert` 模式打开 `ReferenceSpectrumDialog`）、**`Insert` 浮层**（4 Tab：分组 `Variables` / 可搜索 `Functions` / 全部 16 个 `Operators` 含 `<> <= >= = And Or Not` / `Favorites` 带替换确认）、**`?` 快捷键提示**、**`Check` 按钮** | 无 `Yval` / `Spectrum` / `Insert` 浮层 / `?` 提示；行内无 `Check`；改为 **`Add input`**、**`Functions` 弹窗表格**、**`Calculate Equation Preview`**、**`Preview a CSV spectrum`** 开关 |
| 输入声明区 | 无（变量全自动推导） | **`EquationInputFields`**（手工声明最多 12 个 `MethodEquationOperand`：`Name` ≤ 48、`Shape`、`Scope`、`Unit` ≤ 24、`Result series` + 手动预览值 textarea） |
| 补全与诊断 | `[` 自动配对并弹变量补全（含描述 + `Tab` 标记）；**实时函数参数签名高亮提示条**；输入框下方单行诊断 + **`Locate`**（或绿色 `Syntax valid`） | `[` 自动配对 + 已声明操作数补全 + `Math & Trig` 函数补全；**无函数参数签名提示条**；无实时语法校验 |
| `Column` Tab | `columnName`（必填）、`unit`、`Text color`（6 色板 `#20242D` 默认 + Teal/Blue/Amber/Rose/Violet + 实时示例 `1.8642 unit`）、`FormSegmented` 精度模式 + Select（UI：`1–9` 有效数字 / `0–9` 小数位）、只读 `targetTable`（`Pending` 带 `?` tooltip） | **缺失**（后端契约无对应字段） |
| `Conditional` Tab | `IF` 卡片（`freeSolo` 变量 Autocomplete + 8 运算符 `<> <= >= < > = Between NotBetween` + `value1`/`value2` 校验）；`THEN`/`ELSE` 卡片（`None`/`ReplaceWithText`/`AddText`/`StyleChangeOnly` + 文本输入 + 6 语义填充色 + 预览 chip + `applyToRow` 复选框） | **缺失**（后端契约无对应字段） |

---

### 3.4 Equation Studio 三栏弹窗

| 区域 | `spectrum-uv` (`EquationEditor.tsx` Studio) | `flow-pilot` (`EquationTextDialog.tsx`) |
| --- | --- | --- |
| 窗口铬栏 | `min(1200px, 96vw) × min(780px, 92vh)`、左右折叠、最大化、放弃变更确认 | **已基本一致**（额外含 `draft.stale` 提示） |
| 左栏 | 搜索 + 可折叠分组变量树（`Spectra`/`Sample Columns`/`Equations`/`Quant Results`/`Rate Results`/`Sample Tags`/`Individual Samples`/`Replicates`）含 `Spectrum`/`Number` 与 `Preview N/A` 标记 + `Favorites` | 搜索 + 已声明 `operands` 插入列表 + 可折叠 `Declared inputs` 编辑区；下方 4 组（`Method sample columns`/`Earlier steps`/`Managed spectra`/`Favorites`）均为**禁用占位** |
| 中栏工具栏 | `Yval` + `Spectrum` + 快捷运算符（`+ − × ÷ ^ ( )`）+ `?` + `Check` | 仅快捷运算符（`+ − × ÷ ^ ( )`）+ `Check` |
| 中栏公式区 | 6 行输入 + 自动补全 + 实时参数签名提示（含说明）+ 行内诊断 + `Locate` | 6 行输入 + 自动补全 + `EquationFormulaCheck` Alert（仅把极少数 `UnexpectedToken` 标为确认的共享语法错误）+ 缺参数签名提示条 |
| 中栏函数库 | 47 函数（20 Spectroscopy / 6 Statistics / 21 Math & Trig）全部可搜索、筛选、**全部可点击插入完整模板** | 加载后端 `/api/methods/equation-functions` 同一份 47 函数目录（pinned Spectrum UV `95cca4f`），但 **`numericFunctionTemplate` 仅允许 `Math & Trig` 且 `supportsOfflinePreview` 插入**，20 个 Spectroscopy 与 6 个 Statistics 全部禁用（`"No insertion template"`） |
| 右栏上部 | **`FormSegmented`（`Column` \| `Conditional`）** 完整可编辑表单 | 只读 `Output variable`/`Formula Check target`/`Formula Check unit` + 提示 `"Column formatting and conditional output are not connected."` |
| 右栏下部 | 可折叠 **`Live Results`**：最多 8 行合成样品结果（含字体色、条件填充与图标）+ **`Downstream impact`** | **`EquationSpectrumPreview`**：临时 UTF-8 CSV（≤ 4,000 点）单条 `[Spectrum]` 标量预览（含 `0.5 nm` 偏好勾选），无多行样品表与下游联动 |

---

### 3.5 预览面板与参考谱选择器

- **预览面板**：
  - `spectrum-uv` (`ProcessingPreviewPane.tsx`)：始终在前端实时运行合成数据；Equation 选中时 `Current | All Results (N) | Spectrum`（含彩色/条件单元格）；非 Equation 时支持 `Selected / Final` 切换、ECharts 谱图、可点击联动高亮峰表的表格、下方公式表。
  - `flow-pilot` (`EquationPreviewPane.tsx` + `RecordedSpectrumPreview.tsx`)：服务端真实计算、需手动触发；Equation 选中同样有 `Current | All Results (N) | Spectrum` 三页签，但 `Current` 为单次计算结果 + `Inputs` 表，`All Results` 仅汇总各公式独立预览（无整链批量计算）；非 Equation 使用已保存的封存采集做预览 + `Configuration & impact` 摘要。
- **参考谱选择器**：
  - `spectrum-uv` (`ReferenceSpectrumDialog.tsx`)：弹窗含 `All` / `CurrentMethod` / `SavedTask` / `ImportedFile` 标签、搜索、本地 CSV/TSV/TXT 导入、AG Grid 列表、ECharts 预览图，支持 `replace`（Arithmetic/Difference）与 `insert`（Equation 多选）两种模式。
  - `flow-pilot` (`ProcessingReferenceField.tsx`)：行内 `<select>` 浏览并直接暴露 `referenceAcquisitionId`、`referenceArtifactId`、`referenceFormatId`、`referenceSha256` 等原始字段。

---

### 3.6 后端契约与能力差距

| 项目 | 后端现状 | 影响 |
| --- | --- | --- |
| 严格 JSON 反序列化 | `MethodProcessingConfiguration.cs` 启用 `JsonUnmappedMemberHandling.Disallow` | 新增 `Column`/`Conditional`/`favoriteId`/`targetTable` 等字段必须同步改后端契约、校验与 OpenAPI |
| 版本哈希与格式演进 | `248bf92` 已落地 `0002_methods.sql` 基线（`methods.valid_configuration` 强制 `schemaVersion = 1`、`methodType` 与 `processing.preProcessChain`/`postProcessChain` 为数组，禁止 JSONB 内含 `instrumentModel`/`instrumentTier`）；`MethodProcessingRules.cs` 仍计算 `p1-<sha256>` canonical JSON 并新增 `Capabilities(...)` 供 `GET /api/methods/capabilities` 使用 | 新增 `Column`/`Conditional` 字段必须纳入强类型 `MethodConfiguration` 序列化与 `CanonicalStep`；未填写新可选字段时保持 `p1-<sha256>` 逐字节兼容（沿用 `WhenWritingNull`） |
| 发布门禁与公式语法校验 | `248bf92` 已放开全部六类方法发布；`MethodEndpoints.cs` 向 `PublishAsync` 注入 `MethodEquationPreview.IsValidSyntax`（底层 `NumericMethodEquation.Parser(formula, true).Read()`），**任何已启用的 `Equation` 语法不通过都会以 `InvalidEquationDefinition` 拒绝发布** | 阶段 2 插入浮层、`Yval`、`Functions` 模板及阶段 3c 扩展运算符时，**必须确保生成公式通过 `IsValidSyntax`**，否则用户无法发布方法；含启用非 `Equation` 步骤或双阈值时原生 `Scan` 发布走通用修订（`acquisitionType = null`，配置在 `revision.configuration`） |
| 仪器型号与数据库基线 | `248bf92` 已完成 PostgreSQL 五基线迁移重置（`0001_server.sql`–`0005_processing.sql`，原 `0001`–`0035` 已移除）；数据库 `CHECK` 约束仅允许 `Lambda 35 Peak` / `Lambda 365` / `Lambda 365+`；`methods.method_favorites` 已建表 | 阶段 3a/3b **直接基于 `0002_methods.sql` 基线扩展强类型 JSONB 契约与 OpenAPI**（无需兼容已删除的旧迁移）；阶段 3e 的 **Equation 收藏**必须与 `methods.method_favorites`（方法收藏）区分建表 |
| `MethodProcessingStep.Name` | `a2340b6` 已改为仅 `Equation` 拥有可选 `Name`（非 Equation 输入兼容读取但不序列化输出），仅对 `Equation` 校验长度/空白 | 已与 `spectrum-uv` 行为对齐，无需重复开发 |
| 参数数量上限 | `Parameters.Count`：paired PeakTable ≤ 15，PeakTable ≤ 13，其他步骤 ≤ 8 | 如向步骤 `Parameters` 加字段需同步检查上限 |
| Equation 长度/数量 | `Kind = "Formula"`，`Text` ≤ 512，`Operands` ≤ 12，`Operand.Name` ≤ 48，`Operand.Unit` ≤ 24 | 仅靠前端无法突破 |
| 变量名规则 | `ValidVariableName` 强制 ASCII `[A-Za-z_][A-Za-z0-9_]*` | 前端命名与自动重命名需保持该规则 |
| 算子与单位 | `Arithmetic` 仅允许 `+-*/`；`ConvertY` 仅允许 `A`, `%T`, `%R`, `log(1/R)`（缺 `K-M`） | 需后端扩展校验与科学计算实现 |
| 预览目录支持 | `NumericEquationCatalog.cs`（`equation-numeric-preview/4`）47 函数中仅 `Yval`/`Index`/`Mean`/`SD`/`RMS`/`Correl`/`Gradient` 与 21 个 `Math & Trig` 配置了 `PreviewMaxArguments` | 决定哪些函数能做离线数值预览 |
| 草稿/修订并发与另存 | `248bf92` 新增 `ExpectedLibraryVersion`、`EditRevision`（`draft/from-revision`）、`DiscardDraft`（`draft/discard`）、`MoveMany`、`Restore`、`DeleteUnpublished` 以及跨型号/跨类型 `SaveAs`（`adaptConfigurationForModel`）；工作流 `processing.scientific` 已接入方法修订绑定与归档保护 | 阶段 3 改动 `MethodProcessingConfiguration` 时须同步验证 `EditRevision`、跨型号/跨类型 `SaveAs` 与工作流绑定修订读取 |

---

## 4. 不宜原样照搬的点与处理建议

1. **禁止用前端合成假数据替代真实/受控预览**
   - 保持 `flow-pilot` 的真实来源区分（已保存采集 / 手动测试值 / 临时 CSV），仅对齐 UI 布局、列样式与状态呈现，不照搬 `spectrum-uv` 的纯前端合成曲线和伪造样品结果。
2. **禁止弱化参考谱不可变 pinning**
   - 迁入 `ReferenceSpectrumDialog` 的弹窗、搜索、筛选、表格与谱图预览交互，但底层数据源必须继续绑定真实已保存的封存采集版本，完整保存 `AcquisitionId + ArtifactId + FormatId + ContentSha256`。
3. **自动绑定就绪前保留 `Operands` 与 `dependsOn`**
   - 后端仍强校验这两项；在阶段 3d 完成自动推导/绑定前，不要直接删除 UI 入口，只能优化排版与默认折叠状态。
4. **注意 Peak Table `actualDataPoint` 与 `refinePosition` 极性相反**
   - `spectrum-uv` 的 `actualDataPoint = true` 表示**取实际采样点（不插值）**；`flow-pilot` 的 `refinePosition = true` 表示**在网格点间估计（插值）**。不要在未做迁移映射前直接反转参数值。
5. **谨慎处理 Peak Table 双阈值（`thresholdA` / `thresholdT`）**
   - `flow-pilot` 通过 `X-FlowPilot-Peak-Thresholds: 1` 支持双阈值并行草稿，兼容 `ConvertY` 切换 A/%T。决定单/双阈值前不得静默丢弃任一单位的已存值。
6. **统一精度可选范围**
   - `spectrum-uv` 的 `EquationEditor.tsx` 限制有效数字 `1–9`、小数位 `0–9`，但其 Zod schema 与 Peak Table UI 为 `1–15` / `0–15`；`flow-pilot` Peak Table 也为 `1–15` / `0–15`。建议统一采用 `1–15` / `0–15`（若需限 9 位须单独确认）。
7. **`Column` 文字颜色避免硬编码浅色 hex**
   - `spectrum-uv` 默认存 `#20242D`；`flow-pilot` 新增契约建议存语义色板键（`default` / `teal` / `blue` / `amber` / `rose` / `violet`）并在主题层映射亮/暗色。
8. **函数模板避免硬编码 `[All]`**
   - `spectrum-uv` 不少模板硬编码 `[All]`；在 `flow-pilot` 未接入内置上下文变量前，插入模板应优先使用当前已声明的第一个 `NumericSeries` 操作数名或 `[Spectrum]` 占位符。
9. **文案遵循 Minimal Interface Copy**
   - 同步交互与控件结构时去掉 `spectrum-uv` 中冗余副标题、重复 placeholder 和超过 10 词的内联说明，改用简洁标签和 `?` Tooltip。
10. **`FormSegmented` 选项数量上限的显式豁免（`0f77a5d` / `DESIGN.md`）**
   - 最新 `DESIGN.md` 规定互斥短选项 **2–4 项**才用 `FormSegmented`（仅光度模式五个短符号允许 `compactSymbols`），超过上限组件会自动回退为 `FormSelect` 下拉。
   - **已确认例外**：`Smooth` 与 `Derivative` 的 **7 项窗口宽度（`5/9/13/19/25/37/49`）** 破例渲染为 7 段按钮。实施时**不要**在业务组件里绕过共享组件另写一套按钮组，而是在 `DESIGN.md` 登记该例外并在 `FormSegmented` 提供受控的显式豁免 prop（如仅允许短数字窗口档位，窄屏注意换行/最小点击宽度并补单测）。
11. **区分 `method_favorites` 与 Equation 收藏（`7d3e500` / `248bf92` / `0002_methods.sql`）**
   - 已建表的 `methods.method_favorites` 保存的是**用户收藏的方法**，不是 Equation 公式收藏。阶段 3e 设计收藏模板时须使用独立表/契约（如 `equation_favorites`），避免语义混淆。

---

## 5. 分阶段迁移计划

- **阶段 1（本期纳入）**：Pipeline Rail + 9 类非 Equation 步骤参数面板（非 Equation 隐藏 `Step name` 已由 `a2340b6` 完成；本期折叠收纳 `dependsOn`；Peak Table 保留双阈值与 `refinePosition` 语义；遵守 `0f77a5d` 的 `FormTextField` 与 `FormSegmented` 4 项上限）。
- **阶段 2（本期纳入）**：参考谱弹窗 + Equation 行内/Studio 工具栏与实时提示。
- **阶段 3a/3b（本期纳入）**：`Column` 结果列与 `Conditional` 条件格式后端契约、OpenAPI 与前后端 UI（`Column` 精度统一 `1–15` 有效数字 / `0–15` 小数位；同步兼容 `ADR-0006`/`ADR-0007` 目标模型）。
- **阶段 3c/3d/3e（后续切片）**：`Arithmetic` 一元算子 / `ConvertY` `K-M`、自动变量上下文绑定、个人/共享 Equation `Favorites` 收藏模板。

### 阶段 1：纯前端控件、布局与交互对齐（不动后端契约）

- **范围**：Pipeline Rail + 9 类非 Equation 步骤参数面板。
- **涉及文件**：
  - `web/flow-pilot-web/DESIGN.md`（登记 `Smooth`/`Derivative` 7 项窗口宽度豁免）
  - `web/flow-pilot-web/src/shared/ui/form/FormSegmented.tsx`（或对应实现与单测，增加受控豁免参数）
  - `web/flow-pilot-web/src/features/methods/processing/ProcessingChainSection.tsx`
  - `web/flow-pilot-web/src/features/methods/processing/processingChains.ts`
  - （可选）拆分 `web/flow-pilot-web/src/features/methods/processing/ProcessingStepParams.tsx`
- **具体任务**：
  1. Pipeline Rail：Add Step 菜单分两组（`Spectral Transforms` / `Extraction & Calculation`）并给禁用的 `PeakTable` 加 `Max 1` 标签；增加空状态 `Add first step` 按钮；实现 `listbox`/`option` 键盘导航（`ArrowUp`/`ArrowDown`/`Home`/`End`/`Enter`/`Space`）；增加整行拖拽、红点校验徽标、单位转换徽标、参数区右上上游单位显示。
  2. 步骤参数控件对齐（**统一从 `src/shared/ui/form` 引入** `FormTextField`、`FormSegmented`、`FormSwitchRow`、`FormSelect`、`FormInput`、`FormNumberInput`，禁用裸 MUI `TextField`）：
     - ~~非 Equation 步骤隐藏 `Step name` 输入框~~（**已完成**：`a2340b6` 已在前后端彻底实现，仅 `Equation` 拥有并展示 `Equation name`）。
     - `Smooth`：`overRange` 改 `FormSwitchRow`，Start/End 双列补单位与范围 hint；窗口宽度（7 项 `5/9/13/19/25/37/49`）通过 **`FormSegmented` 显式豁免参数**渲染为 7 段按钮（同步更新 `DESIGN.md` 并确保窄宽容器不溢出）。
     - `Derivative`：阶数（`1..4`，4 项）改 **`FormSegmented`**；窗口宽度（7 项 `5/9/13/19/25/37/49`）同样通过 **`FormSegmented` 显式豁免参数**渲染为 7 段按钮。
     - `Normalize`：`flag`（2 项）、`zeroPoint`（3 项）改 `FormSegmented`；数值框补单位与范围 hint。
     - `Arithmetic`（暂保持 4 算子）：操作数来源（2 项）改 `FormSegmented`。
     - `Difference`：`autoFactor`（2 项）改 `FormSegmented`。
     - `ConvertX`：单位下拉改全称标签；`delta` 补目标单位后缀与 `0.0001 – 10000` hint。
     - `ConvertY`：补 `Upstream ordinate` 展示、`?` 兼容说明 tooltip，并按上游单位禁用不兼容目标（`K-M` 留待阶段 3c）。
     - `Interpolate`：Start/End 双列 + 三框补单位与范围 hint。
     - `PeakTable`：拆分为 **`Detection` \| `Formatting` 双页签**；**保留双阈值草稿机制（`thresholdA` + `thresholdT`）并做好视觉分组**；`peaks`/`bases`/`refinePosition` 改 `Checkbox`（**保留 `refinePosition` 底层极性与文案**）；新增 `All Peaks` / `Top X` `FormSegmented`（双向映射可空 `topCount`）；`Formatting` 精度模式（2 项）改 `FormSegmented` 并显示轴单位（`1–15` 有效数字 / `0–15` 小数位）。
  3. **`dependsOn` 复选框默认折叠收纳**在参数区底部，保留完整功能直至阶段 3d 自动绑定就绪。
- **验收与测试**：
  - 更新/补充 `ProcessingChainSection.test.tsx` 与 `peakTablePrecision.test.ts`（分组菜单、`Max 1`、键盘导航、双页签 Peak Table、`All Peaks`/`Top X`、`ConvertY` 禁用、双阈值回归）。

---

### 阶段 2：Equation 编辑效率与参考谱弹窗对齐（不动核心保存契约）

- **范围**：参考谱弹窗 + Equation 行内/Studio 工具栏与实时提示。
- **涉及文件**：
  - `web/flow-pilot-web/src/features/methods/processing/ProcessingReferenceField.tsx`（或新增 `ReferenceSpectrumDialog.tsx`）
  - `web/flow-pilot-web/src/features/methods/processing/EquationFormulaFields.tsx`
  - `web/flow-pilot-web/src/features/methods/processing/EquationOperandEditor.tsx`
  - `web/flow-pilot-web/src/features/methods/processing/EquationFunctionPicker.tsx`
  - `web/flow-pilot-web/src/features/methods/processing/EquationTextDialog.tsx`
  - `web/flow-pilot-web/src/features/methods/processing/equationFunctionInsertion.ts`
- **具体任务**：
  1. **封装 `ReferenceSpectrumDialog`**：采用 MUI `Dialog` + 项目现有 AG Grid v36 主题（注意沿用 `248bf92` 的 AG Grid v36 `getCellValue(..., from: 'data')` 约定）+ 谱图预览，支持分类 Tab、搜索、预览与单/多选；底层保留并回传完整 `MethodSpectrumReference`（SHA-256 不可变 pin）。供 `Arithmetic`、`Difference` 复用。
  2. **Equation 工具栏补齐**：
     - 行内与 Studio 新增 **`Yval` 辅助插入面板**（`WavelengthProgram`/`WavelengthQuant` 显示离散波长快捷 chip）。
     - 行内新增 **`Insert` 浮层**（Variables / Functions / Operators 16 项 / Favorites 占位提示）、**`?` 快捷键 Tooltip**、行内 **`Check` 按钮**（复用 `useEquationFormulaCheck`）。
     - 在 Studio 中栏补充 `Yval`、`Spectrum`、`?` 按钮，并**对照 `MethodEquationPreview.IsValidSyntax` 明确标识运算符与函数的“发布校验/预览支持”状态**（避免插入 `PublishAsync` 会拒绝的语法而无提示）。
  3. **实时函数参数签名提示条**：在 `EquationOperandEditor` 内基于后端 `/api/methods/equation-functions` 目录解析光标所在函数调用并高亮当前参数位置。
  4. **扩展函数插入模板**：核对后端 `NumericEquationCatalog.cs` 中带 `PreviewMaxArguments` 的函数（`Yval`/`Index`/`Mean`/`SD`/`RMS`/`Correl`/`Gradient` 等），放开其插入模板（优先绑定已声明操作数名或 `[Spectrum]`，避免硬编码 `[All]`）。
  5. **级联重命名（可选）**：如需在修改 `variableName` 时同步更新其他步骤公式引用，应在 `methodEditorStore.ts` 中使用 token/AST 级安全替换（排除字符串与子串误替换）并提示替换数量。
  6. **删除被引用 Equation 确认**：对齐 `spectrum-uv` 的下游依赖确认弹窗。
- **验收与测试**：
  - 更新 `ProcessingReferenceField.test.tsx`、`EquationFormulaFields.test.tsx`、`EquationOperandEditor` 相关用例、`EquationFunctionPicker.test.tsx`、`equationFunctionInsertion.test.ts`、`EquationTextDialog.test.tsx`。

---

### 阶段 3：Equation 缺失业务契约与完整 3-Tab 同步（需后端 + OpenAPI + 迁移）

建议拆为 5 个可独立评审、独立测试的子切片：

- **涉及后端/契约**：
  - `src/Modules/FlowPilot.Modules.Methods/Contracts/MethodProcessingConfiguration.cs`
  - `src/Modules/FlowPilot.Modules.Methods/Domain/MethodProcessingRules.cs`
  - `src/Modules/FlowPilot.Modules.ScientificProcessing/Domain/NumericEquationCatalog.cs`、`NumericMethodEquation.cs` 及预览/执行器
  - `web/flow-pilot-web/src/features/methods/MethodRevisionDocument.tsx`（确认非原生可执行修订中 `Column`/`Conditional` 字段的可读渲染，避免裸 `JSON.stringify`）
  - 重新生成 `web/flow-pilot-web/contracts/openapi.json` 及 `web/flow-pilot-web/src/infrastructure/http/generated/schema.d.ts`

1. **3a. `Column` 结果列配置契约 & UI（本期纳入）**
   - 契约新增可选 `equationResult`（`columnName`、`unit`、语义 `color`、`decimalSetting`：**统一 `1–15` 有效数字 / `0–15` 小数位**）及推断只读 `targetTable`。
   - 前端行内新增 `Formula | Column` Tab；Studio 右栏开放 `Column` 表单。
2. **3b. `Conditional` 条件格式契约 & UI（本期纳入）**
   - 契约新增可选 `condition`（`targetVariable`、`operator` 8 种、`value1`/`value2`、`trueAction`/`falseAction` 含语义填充色与 `applyToRow`）。
   - 前端行内补齐第 3 个 `Conditional` Tab；Studio 右栏改为 `FormSegmented`（`Column` \| `Conditional`）；预览表格渲染字体色、语义填充与图标。
3. **3c. 处理算子与单位补齐（后续切片）**
   - 后端评估并扩展 `Arithmetic` 一元算子（`log`/`ln`/`sqr`/`sqrt`）、`ConvertY` 的 `K-M` 转换，以及 `Equation` 逻辑/比较运算符校验（**同步更新 `NumericMethodEquation.Parser` 与发布门禁 `IsValidSyntax`**），并同步更新 `docs/architecture/14-method-library.md` 处理能力表。
4. **3d. 变量上下文与自动绑定（后续切片）**
   - 将 Studio 左栏 `Method sample columns`、`Earlier steps`、`Managed spectra` 从禁用占位接入真实可选上下文；选中后自动写入 `operands` 与 `dependsOn`，逐步降低手工填写 `EquationInputFields` 的成本。
5. **3e. Equation `Favorites` 收藏模板（后续切片）**
   - 设计独立持久化表（**不混用**已落地的 `0002_methods.sql` 方法收藏表 `methods.method_favorites`）与 API，接通 `Equation name` 收藏 Autocomplete、星标保存/关联锁定/`Detach to customize`、`Insert > Favorites` 以及 Studio 左栏收藏列表。

- **阶段 3 关键风险与回归要求**：
  - **版本哈希与 `0002_methods.sql` 基线兼容**：新增可选字段为空/省略时，`MethodProcessingRules.Revision` 生成的 `p1-<sha256>` canonical JSON 必须与改动前逐字节一致（沿用 `a2340b6` 的 `WhenWritingNull` 策略）；数据库 JSONB 仍须满足 `methods.valid_configuration`（不向 `configuration` 写入 `instrumentModel`/`instrumentTier`），测试夹具**不要使用已移除的 Lambda 45**。
  - **全链路回归**：验证新基线空库迁移（`PostgresMigrationTests`）、方法发布门禁（`MethodBaselineTests` 与 `InvalidEquationDefinition`）、草稿/修订切换（`EditRevision`/`DiscardDraft`）、跨型号/跨类型 `SaveAs`（`SaveMethodCopyDialog` / `adaptConfigurationForModel`）、工作流处理绑定（`WorkflowMethodProcessingTests`）、版本冲突对比（`MethodVersionConflictDialog`）以及 OpenAPI / `schema.d.ts` 同步无手工漂移。

---

## 6. 已确认的决策项

以下 6 项设计决策已确认，协作者直接按此落实：

1. **本期交付范围**：**同步启动阶段 3a/3b**（在阶段 1 + 阶段 2 前端对齐的同时，扩展后端 `MethodProcessingConfiguration` 与 OpenAPI，打通 Equation 的 `Formula | Column | Conditional` 三页签）；阶段 3c/3d/3e 留作后续切片。
2. **Peak Table 阈值策略**：**保留双阈值**（保留 `X-FlowPilot-Peak-Thresholds: 1` 双阈值草稿机制，UI 上按视觉分组对齐，避免 `ConvertY` 切换 A/%T 时丢失另一单位配置）。
3. **Peak Table 极性语义**：**保留 `refinePosition`**（底层语义与文案不变，仅将控件由 `Switch` 改为 `Checkbox`，不反向映射为 `actualDataPoint`）。
4. **非 Equation 步骤的 `Step name` 与 `dependsOn`**：**隐藏 `Step name`（已由 `a2340b6` 在前后端彻底完成），保留 `dependsOn`**（在阶段 3d 自动绑定就绪前，将 `dependsOn` 复选框默认折叠收纳在参数区底部）。
5. **Equation `Column` 精度范围**：**统一 `1–15` 有效数字 / `0–15` 小数位**（与 `flow-pilot` 现有 Peak Table 及 `spectrum-uv` Zod schema 保持一致）。
6. **`Smooth` / `Derivative` 窗口宽度（7 项）控件形式**：**破例渲染为 7 段按钮**（`5/9/13/19/25/37/49`，对齐 `spectrum-uv`）。实施时须同步在 `DESIGN.md` 登记例外并在 `FormSegmented` 增加显式受控豁免参数（避免绕过共享组件手写按钮组），同时验证窄宽容器下不溢出。

---

## 7. 交付与验证检查清单

每完成一个切片，提交前请核对：

- [ ] 前端：运行受影响的 Vitest 单测（如 `ProcessingChainSection.test.tsx`、`EquationTextDialog.test.tsx`、`FormControls.test.tsx` 等）及类型检查/构建（按仓库 pnpm 脚本执行）。
- [ ] 后端（阶段 3）：运行 `FlowPilot.Modules.Methods`、`FlowPilot.Modules.ScientificProcessing` 与受影响的 `Host.FunctionalTests`（含 `MethodProcessingContractTests`、`MethodBaselineTests`、`PostgresMigrationTests`、`WorkflowMethodProcessingTests` 及旧版 `p1-<sha256>` canonical JSON 兼容性测试）。
- [ ] 契约（阶段 3）：同步重新生成 `web/flow-pilot-web/contracts/openapi.json` 及 `web/flow-pilot-web/src/infrastructure/http/generated/schema.d.ts`，确认无手改生成文件。
- [ ] UI 规范：统一从 `src/shared/ui/form` 引入表单控件（无新增裸 MUI `TextField`）；已同步在 `DESIGN.md` 登记 `Smooth`/`Derivative` 7 段窗口宽度豁免并通过 `FormSegmented` 单测与窄容器显示验证；符合 Minimal Interface Copy；无硬编码浅色 hex 破坏暗色模式；未引入合成假数据或弱化 SHA-256 引用校验；测试夹具不使用 Lambda 45。
- [ ] 文档与 diff：运行 `git diff --check`，列出修改文件、已跑验证命令与结果、跳过项与未解决风险。
