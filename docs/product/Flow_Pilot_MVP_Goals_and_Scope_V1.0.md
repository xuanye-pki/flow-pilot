---
title: Flow Pilot — MVP 目标与范围报告
version: '1.0'
status: Active
language: zh-CN
document_type: Product MVP Scope Baseline
companion: Flow_Pilot_MVP_Quick_Checklist_V1.0.md
---

# Flow Pilot — MVP 目标与范围报告 V1.0

> **定位：** 最小可用的 UV-Vis 科学分析工作流产品（Scientific Analysis Workbench），而不是仅能运行节点的工作流引擎。
>
> **实施策略：** Correctness-Gated Vertical MVP（正确性门禁驱动的纵向 MVP）。裁剪功能广度，不裁剪已启用路径的科学正确性、数据完整性、执行安全与恢复责任。
>
> **状态：** 现行产品 MVP 范围基线。具体未决项见 §12，工程实现和验收状态由配套检查表记录。已接受的 ADR 继续有效。

## 0. 文档控制

| 属性 | 内容 |
|---|---|
| 项目 | Flow Pilot |
| MVP 产品名称 | Scientific Analysis Workbench |
| 核心域 | Scientific Analysis Orchestration |
| 核心价值 | 流程可配置、分析可组合、结果可追溯 |
| 首要业务场景 | 样品派生、多方法测量、多源科学计算 |
| 其他核心场景 | 常规批量分析、方法开发与重处理、动态分析与异常恢复 |
| 首要部署 | Standalone Profile；Browser First |
| 设备范围 | 单工作站、单台真实 UV-Vis 仪器；人工制样 |
| 前端 | React + TypeScript，专业桌面式工作台 |
| 后端 | .NET / C# 模块化单体；DeviceHost 独立进程 |
| 业务边界 | 8 个业务 BC + EXT-01 既有 Product Security |
| 验收依据 | 真实业务场景、科学验证、架构测试及故障注入证据 |
| 配套文件 | [MVP 快速检查表](Flow_Pilot_MVP_Quick_Checklist_V1.0.md) |

**效力说明。** 本报告维护产品范围、实施切片和发布要求。[DP-01 实施基线](../architecture/00-first-release-baseline.md)用于追溯既有机制和证据。[已接受的架构决策](../architecture/11-decision-catalog.md)和[领域不变量](../architecture/12-invariants.md)适用于相关路径。`Must` 为首版交付范围，`Should` 为后续增强，`Later` 为暂缓实施，`Conditional` 仅在对应业务需要且适用门禁通过时启用。节点数量、具体算法、格式和产品模式等未决细节在 §12 跟踪。

## 1. 产品定位与目标用户

### 1.1 产品目标

使实验室分析人员能够自主定义、执行、监控和复用科学分析流程，完成从样品输入、制样、仪器测量、科学计算、质量判定到结果输出的业务闭环，并追溯每一个科学结果的实际产生依据。

系统重点解决传统固定测量流程难以表达的科学分析问题：同一原始样品派生多个物理样品、不同样品使用不同方法、动态调整合法分析参数、多源数据组合、扫描一次后多次计算，以及安全可恢复的长时间工作流。

### 1.2 三层 MVP 目标

| 层次 | 验证目标 | 交付结果 |
|---|---|---|
| Product MVP | 真实用户可以完成实际分析业务 | 可设计、运行、监控、重处理及输出结果的产品 |
| Architecture MVP | 同一套专业能力可被不同流程及独立任务复用 | 可配置拓扑、版本化契约、专业模块和扩展机制 |
| Engineering MVP | 正确性、安全及可靠性可被验证 | 可靠持久化、恢复、设备排他、科学验证与证据保护 |

### 1.3 目标用户

| 用户 | 核心诉求 |
|---|---|
| 实验室分析人员 | 按定义完成日常分析、处理异常、获得结果 |
| 方法开发人员 | 调整方法与算法，复用原始数据进行预览及正式计算 |
| 工作流设计人员 | 组合节点、配置绑定、发布并复用工作流 |
| 管理及审核人员 | 查看执行、结果、来源、质量及正式证据 |

## 2. 五个核心业务能力

| ID | 能力 | 最小价值及验证对象 |
|---|---|---|
| CAP-01 | 可配置工作流拓扑 | 用户无需修改后端代码即可组合业务节点、顺序、分支、循环、并行及汇聚；验证 Definition / ExecutionPlan / Runtime |
| CAP-02 | 灵活样品分析 | 样品派生、重复制样、重复测量、动态样品表、多方法；验证 Sample / Lineage / SampleTable / Iteration |
| CAP-03 | 动态方法 | 合法运行期参数调整、每次实际采集独立 MethodSnapshot、处理配置独立冻结；验证 Method / Acquisition / Snapshot |
| CAP-04 | 多源科学处理 | 当前、历史及导入数据组合，一次采集多次处理，跨样品、跨方法分析；验证 Binding / Artifact / Pipeline / Reprocessing |
| CAP-05 | 可靠执行及追溯 | 人工等待、暂停恢复、取消、异常、断线和崩溃恢复；验证 Persistence / Fencing / Recovery / Evidence |

## 3. 核心业务验收场景

四个场景归并了[既有 S01～S06 纵向验收场景](../architecture/04-verification-and-release.md#纵向验收场景与扩展回归)。每个场景同时验证适用的故障注入和专业门禁。

### SC-A：常规批量样品分析

```mermaid
flowchart TD
    A[录入样品表] --> B[仪器准备 / 基线]
    B --> C[ForEach：逐个样品测量]
    C --> D[光谱处理 / 定量计算]
    D --> E[统计与 QC]
    E --> F{科学判定}
    F -->|Pass| G[报告生成]
    F -->|Fail| H[人工处置 / 有界纠正]
    F -->|Unknown / Error| I[等待核对或显式异常处置]
```

| 验收 ID | 通过条件 |
|---|---|
| SC-A01 | 可创建动态 SampleTable；输入可授权编辑、正式输出只读绑定 |
| SC-A02 | ForEach 对实际准入成员执行，封闭集合后不再增加成员 |
| SC-A03 | 仪器准备、测量、光谱处理及定量形成真实数据闭环 |
| SC-A04 | 按声明观察单位计算统计指标，QC Fail 不等于技术失败；Unknown/Error 不默认通过或走普通默认路径 |
| SC-A05 | Pass 分支生成冻结实际输入的基本报告；Fail 分支进入明确人工或有限纠正路径 |

### SC-B：样品派生、多方法测量与结果合并（首要差异化场景）

```mermaid
flowchart TD
    S[原始 Sample S0] --> P[实际人工制样确认]
    P --> S1[派生 Sample S1]
    P --> S2[派生 Sample S2]
    S1 --> A1[Acquisition A1 / MethodSnapshot M1]
    S2 --> A2[Acquisition A2 / MethodSnapshot M2]
    A1 --> D1[Spectrum Artifact D1]
    A2 --> D2[Spectrum Artifact D2]
    D1 --> J[Join / 冻结实际输入]
    D2 --> J
    J --> C[多源科学计算]
    C --> R[正式结果及追溯]
```

| 验收 ID | 通过条件 |
|---|---|
| SC-B01 | 实际确认的两份派生样品有独立 SampleId；记录真实制样谱系，不以计划行代替物理事实 |
| SC-B02 | 两个派生样品分别绑定不同方法；每次采集记录独立 Acquisition 与 MethodSnapshot |
| SC-B03 | 逻辑路径可并行推进，单台设备的物理采集保持唯一有效执行者 |
| SC-B04 | Join 汇聚真实成员；通过显式 Binding 消费两份光谱，冻结实际输入；Join 不等于平均 |
| SC-B05 | 多源算法及输入可配置，满足科学类型、单位、坐标和适用性契约；结果可回溯至两次采集及原始 Sample |

### SC-C：方法开发与数据重处理

```mermaid
flowchart TD
    A[一次真实 Acquisition] --> D[不可变原始 Spectrum]
    D --> P[配置 A：临时预览]
    D --> C1[配置 B：正式计算]
    D --> C2[配置 C：正式计算]
    C1 --> R1[独立 Artifact B]
    C2 --> R2[独立 Artifact C]
    R1 --> O[作用域 OutputSlot]
    R2 -->|合法 CAS 提升| O
```

| 验收 ID | 通过条件 |
|---|---|
| SC-C01 | 独立 Measurement Task 或方法开发操作不必创建 WorkflowInstance |
| SC-C02 | 修改测量参数仅影响后续合法采集，不覆盖既有实际快照 |
| SC-C03 | 同一原始光谱可反复调整处理参数；预览不发布正式输出或触发正式下游副作用 |
| SC-C04 | 多次正式计算具备独立计算事实、配置快照及 Artifact；不隐式重扫、不覆盖既有事实 |
| SC-C05 | 当前输出通过合法依赖校验及 CAS 更新；历史固定引用仍指向原数据；终态 Workflow 重处理使用独立 ReprocessingSession |
| SC-C06 | 授权历史数据或一种外部格式的兼容光谱可直接参与计算，不制造虚假 Acquisition |

### SC-D：动态分析与异常恢复

```mermaid
flowchart TD
    A[启动批量分析] --> B[PauseRequested]
    B --> Q{实际安全静止?}
    Q -->|是| P[Paused]
    Q -->|未知| U[核对原操作 / 保留责任]
    U --> Q
    P --> C[增加样品 / 合法调整方法]
    C --> D[Resume：重新核验资格]
    D --> E[继续执行]
    E --> F[封闭集合 / 结算]
    E -.-> X[断线 / 进程崩溃]
    X --> R[恢复原责任 / 核对证据]
    R -->|合法继续| E
    R -->|未知| U
```

| 验收 ID | 通过条件 |
|---|---|
| SC-D01 | 暂停先关闭新普通受理，满足实际安全静止条件才进入 Paused |
| SC-D02 | 在合法开放范围内增样、排除及调整配置，保留已发生事实；不修改已发布拓扑 |
| SC-D03 | 恢复原执行身份，重新核验资格；成员准入与 Seal 竞争不能产生非法成员 |
| SC-D04 | Server / DeviceHost 重启、重复派发、人工长等待、迟到回执均可恢复原责任 |
| SC-D05 | 设备操作 Unknown 时核对原 OperationId，不盲目重扫或无证据释放设备；部分数据真实保留 |

### 3.5 与既有验收场景的关系

| 既有场景 | 本报告覆盖 |
|---|---|
| S01 物理派生、多方法、Join | SC-B |
| S02 独立方法开发与重处理 | SC-C |
| S03 动态批次、导入、集合封闭 | SC-A / SC-C / SC-D |
| S04 校准、定量、统计、QC、人工处置 | SC-A / SC-B |
| S05 故障恢复、部分数据、迟到回执 | SC-D + 正确性门禁 |
| S06 数据保护、正式报告、适用 ES | SC-A / SC-C + 正确性门禁 |

## 4. 功能范围（Product Backlog 基线）

各领域的 Must 为产品交付要求。正式启用专业路径时同步满足适用的安全门禁，并使用真实权限和正式结果验收。

| ID / 领域 | Must — 首版 | Should — 后续增强 | Later — 暂不实施 |
|---|---|---|---|
| WF / Workflow | 可视化设计、节点配置、数据绑定、保存/验证/发布/版本；顺序、Condition、ForEach、Parallel、Join；人工等待；启动/暂停/恢复/取消；监控；可信节点扩展；有界纠正循环 | 可复用子工作流、高级嵌套循环 | 模板市场、任意用户脚本节点（未经批准不开放） |
| SP / Sample | 原始样品、样品表、动态 Input/Output/Expression 字段；人工制样、分装/稀释、谱系；Replicates/Measurements；分组、增样/排除、实例局部隔离 | 复杂多来源混合制样 | 自动制样设备、完整库存管理 |
| MT / Method | 创建/编辑/保存/发布；测量与处理参数；动态绑定及样品级覆盖；独立 MethodSnapshot 和 ProcessingConfigSnapshot（实际快照由专业 Owner 持有） | 方法差异比较 | 高级模板继承 |
| MI / Measurement & Instrument | 独立 Task 与工作流委托；仪器连接/状态、独占、必要准备、真实光谱采集及实时显示；完整性、可靠保存；暂停/取消/安全停止、断线/Unknown 核对 | 更多仪器型号 | 多仪器同时测量、自动进样等高级附件 |
| PR / Scientific Processing | 可信 Processor、ExpressionEngine；类型/单位/科学语义；基础光谱处理、多源计算、可配置 Pipeline；标准曲线拟合/浓度；Mean/SD/RSD；QC、预览、手动正式重处理、依赖失效 | 自动纯计算重处理 | Pipeline 内部并行、高级化学计量学 |
| SD / Scientific Data | 统一 Spectrum、不可变 Artifact、原始与处理数据、结构化结果；历史引用、一种受控外部光谱格式；来源及依赖；Current 与历史事实分离；保护/完整性/可靠读取、基础备份恢复 | 按实际需求扩展导入与查询能力（非首版承诺） | 自动 GC、物理去重、冷热归档、全量历史迁移 |
| RS / Reporting & Security | 复用用户权限/Audit Trail；基本模板、报告生成/历史查看/冻结、本地文件导出、基本审核与发布；ES 接口适配和验证 | 按需求扩展报告及可验证交付目标 | 高级报告设计器、LIMS 双向集成、复杂多级审批 |

**Conditional：** 正式电子签名业务按首版产品模式及门禁启用；如业务要求正式签署，则签署安全门禁是发布必需项，不能用 STD 绕过。现有安全系统和报告模板的可复用性不等于已通过接口和能力验收。

### 4.1 能力语义约束

- Replicates / Measurements 为物理派生语义；同一真实样品多次扫描是多个 Acquisition，不凭扫描数新增 Sample。
- Method 管理可编辑及发布配置；Measurement 持有实际采集快照，Scientific Processing 持有实际处理快照。
- Workflow 与独立 Task 共享专业能力；不能为同一执行范围建立两个权威调度者。
- 科学 Pipeline 内部可以顺序拓扑执行，不要求每个 Step 都成为 Workflow NodeExecution。
- 原始数据、实际计算及正式证据不可静默覆盖；无可靠删除隔离证明时关闭危险物理删除与自动 GC。

## 5. 首批节点语义

建议初始节点面板包含约 12 种语义类型。控制结构不强制实现为独立专业 NodeExecutor。

| 分类 | 节点 | 职责 |
|---|---|---|
| Control Flow | Start | 入口控制 |
| Control Flow | End | 合法出口与结算 |
| Control Flow | Condition | 条件求值、实际路径决定 |
| Control Flow | ForEach | 有界集合迭代与成员准入 |
| Control Flow | Parallel | 结构化逻辑并行 |
| Control Flow | Join | 按实际路径/封闭成员进行汇聚 |
| Laboratory | HumanTask | 指导、输入、确认、持久化等待及处置 |
| Laboratory | SamplePreparation | 调用样品专业操作、记录真实制样事实 |
| Laboratory | Measurement | 专业 Task 委托与真实采集协调 |
| Scientific | Calculation | 调用科学 Pipeline、算法、拟合及统计 |
| Scientific | Evaluation / QC | 科学条件求值与评价证据 |
| Output | Report | 正式报告生成与冻结证据 |

首版纳入有界纠正能力。DSL 表达方式及是否使用独立 Loop 结构尚待确认。再次执行物理操作须核对原操作并经过相应受理门禁。禁止任意回边或通用重试重放物理操作。导入数据可由合法数据绑定或专业入口提供。节点表用于确认初始设计，最终注册清单随 NodeTypeContract 冻结。

```text
CalculationNode
└── ProcessingPipeline
    ├── SmoothingProcessor
    ├── DerivativeProcessor
    ├── BaselineCorrectionProcessor
    └── StatisticsProcessor
```

避免为每个算法、样品角色或设备动作建立不同 Runtime 节点继承体系。优先通过 Configuration、Contract、Processor、Adapter 扩展。新增可信专业算法不应要求修改 Workflow Runtime。

## 6. 前端产品范围

沿用 UI-01 已接受的 Desktop-oriented Modern Scientific Workbench、Workspace-oriented Shell、Managed Document Workbench、Scoped Session-oriented Modular Architecture。

```mermaid
flowchart TB
    S[Application Shell] --> N[Activity Bar / Navigation]
    S --> D[Document Host / Tabs]
    S --> G[Global Commands / Status]
    D --> W[Workspace Session]
    W --> C[Workspace Commands]
    W --> L[Workspace Layout]
    L --> P[Primary Content]
    L --> I[Optional Inspector / Tools]
```

| ID | 工作空间 | 最小职责 |
|---|---|---|
| UI-01 | Home | 进行中的工作、常用入口；不建设完整 Dashboard |
| UI-02 | Workflow Designer | 节点面板、画布、Inspector、绑定、验证、保存、发布 |
| UI-03 | Workflow Monitor | 执行拓扑、节点状态、人工任务、异常及核对 |
| UI-04 | Measurement | 样品表、光谱图、方法参数、测量操作 |
| UI-05 | Method Editor | 测量与科学处理参数编辑 |
| UI-06 | Sample Table | 样品组织、动态列、制样及派生 |
| UI-07 | Scientific Analysis | 多源计算、预览、正式重处理 |
| UI-08 | Data Explorer | 历史数据、光谱及实际来源 |
| UI-09 | Report Viewer | 基本报告生成、历史报告查看 |
| UI-10 | Instrument | 连接、真实状态、安全操作及原操作核对 |

上述为工作空间职责清单，不要求十个独立路由或完整大型页面；可复用专业视图与文档。

首版保持 MUI Material、AG Grid Community 及已确定的专业组件组合（包括 ECharts、React Flow 等）、品牌色 `#4600B9`、独立 Document Session、单组 Tabs、Open or Activate、Dirty Guard、上下文命令、基础布局恢复及正交状态呈现。具体组件版本、许可证、性能和 API 协议仍需核验。

UI 状态与领域事实分离：关闭 Tab 不取消实际任务；重连不自动重放命令；草稿保存不等于发布或正式科学提交；真实仪器操作资格由服务端权威判定。前端 Mock 仅用于明确标识的原型验证。

## 7. Architecture MVP

```mermaid
flowchart TB
    UI[React Scientific Workbench] --> API[ASP.NET Core Server / Composition Root]
    subgraph Server[Modular Monolith]
        WF[BC-01 Workflow]
        SP[BC-02 Samples]
        MT[BC-03 Methods]
        ME[BC-04 Measurement]
        IN[BC-05 Instruments]
        PR[BC-06 Scientific Processing]
        SD[BC-07 Scientific Data]
        RP[BC-08 Reporting]
        RT[Shared Technical Runtime]
    end
    API --> WF
    API --> ME
    API --> RP
    WF -. 公开契约与适配器 .-> ME
    WF -. 公开契约与适配器 .-> PR
    ME -. 专业操作 .-> IN
    ME -. 可靠提交 .-> SD
    PR -. 可靠提交 .-> SD
    RT -. 窄 SPI .-> WF
    RT -. 窄 SPI .-> ME
    RT -. 窄 SPI .-> PR
    API --> DB[(关系型事务资源)]
    SD --> PS[(Scientific Payload Store)]
    API -. 集成 .-> SEC[EXT-01 Product Security]
    IN <-->|版本化独立协议| DH[DeviceHost 独立进程]
    DH --> DEV[真实 UV-Vis 仪器]
```

图为逻辑职责与协作示意，不是 Assembly ProjectReference 图；未绘制全部交互。遵守 NT-01：每 BC 一个 Assembly，BC 之间不直接 ProjectReference，通过 Consumer-owned Port、Integration Adapter 与 Provider Public Contracts 协作；Composition Root 装配，DeviceHost.Protocol 独立 Assembly；Minimal BuildingBlocks，不建 SharedKernel。

| ID | 架构能力 | MVP 要求 |
|---|---|---|
| AR-01 | 模块化单体 | 8 BC 各自权威、内部实现封装；Architecture Tests / Allowlist / Public API / CI 门禁 |
| AR-02 | 部署与设备隔离 | Standalone 优先；Browser First；独立 DeviceHost；Server 权威、Host 持久化 Journal/Spool 与物理排他 |
| AR-03 | 定义与扩展 | 固定 DefinitionRevision/ExecutionPlan；可信 Registry/Executor/Processor/Adapter；实际版本可追溯 |
| AR-04 | 调度与恢复 | Domain Pull + Work Ledger + Signal + RecoveryScanner；有界 Worker、持久化 Wait、专业 Reconciler |
| AR-05 | 并发与控制 | Claim/Lease/Fence、Domain Admission Gate、ControlEpoch、Pause 屏障、预算、设备独占 |
| AR-06 | 跨域与事务 | 单一事实 Owner、稳定委托、短事务、按需 Outbox/Inbox、原操作恢复 |
| AR-07 | 科学数据协调 | 实际输入冻结、不可变 Artifact、完整 Manifest、必要保护、权威依赖验证及 CAS |
| AR-08 | 科学计算复用 | 独立 Task、Workflow、重处理共享专业科学计算能力，不创建中央万能执行者 |

数据库品牌、ORM、通信协议、具体 SDK/.NET 版本及 Payload Store 技术不在本次范围报告内锁定。较早 PilotFlow DSL 评审稿的候选方案不替代后续 Accepted 架构。

## 8. 正确性与安全门禁

Runtime Kernel 以适用的 P0-Core 通过为验收条件。P0-Conditional 在对应路径正式启用前通过。安全与一致性验证随真实路径实施。

| ID | 门禁 | 最小要求 | 参考故障测试 |
|---|---|---|---|
| G-01 | Core：持久化责任 | Activation/Wait/Delegation/Operation 有可靠 Owner；丢 Signal、重复消息、早到响应及重启均不丢责任 | FT-01、05、06、21、22、26 |
| G-02 | Core：执行权 | Claim 与专业 Admission 分离；Fence 单调且拒绝旧写入，真实迟到证据仍可接收 | FT-02～04、07 |
| G-03 | Physical：设备安全 | 排他、Journal、Spool、真实回执、Unknown 核对；无依据不重扫、不宣告静止、不释放 | FT-08、09、13～16、25 |
| G-04 | Data：可靠内容与保护 | 部分数据真实保留，可靠 Commit、幂等、完整性、保护先行；无可靠删除保证时禁用 GC | FT-17～19 |
| G-05 | Output：正式输出 | 冻结真实依赖、完整 Manifest、必要保护与权威依赖校验/CAS；旧结果不可夺权 | FT-20 |
| G-06 | Workflow：集合与控制 | 实际成员准入/Seal 原子化、预算上限、暂停/取消保留已受理责任 | FT-07～11、26 |
| G-07 | Compute：科学验证 | Golden Dataset、算法版本及容差、类型/单位/适用性；有界资源，预览不驱动正式副作用 | FT-12 + Golden Dataset |
| G-08 | Reporting：证据与交付 | 报告冻结实际依据，文件与外部效果可核对，丢 ACK 不盲目重发 | FT-23 |
| G-09 | ES：签署 | 既有安全接口、权限和真实内容/版本绑定；签署与业务 CAS 独立，证据保留 | FT-24 |
| G-10 | 产品安全及运维 | 权限、Audit Trail、状态新鲜度、基本备份恢复、实际异常核对入口及离线工作站验证 | 对应 UI、存储、安全集成测试 |

FT 编号沿用既有故障矩阵。[MVP 故障验证](../architecture/04-verification-and-release.md#mvp-故障验证)维护当前路径的断言和适用性，包含可复用的 DP-01 断言和产品 MVP 的补验要求。G 编号用于发布检查索引。

### 8.1 可裁剪与不可裁剪

| 可以简化 | 不得降低 |
|---|---|
| 一种仪器、一个工作站 | 实际设备排他及安全恢复 |
| 少量节点、算法、报告格式 | 版本、执行身份、冻结输入和证据 |
| 顺序科学 Pipeline | 科学计算结果正确性及完整性 |
| 简单 ForEach、人工制样 | 成员准入/封闭及真实物理事实 |
| 手动重处理 | 依赖失效、正式输出 CAS |
| 暂停自动 GC、复杂归档 | 原始数据及正式引用保护 |
| 简化异常 UI | Unknown 的真实性和恢复责任 |

禁止内存队列作为唯一状态权威、MethodId 代替实际快照、超时盲目重扫、覆盖历史科学事实、单一全局 Status 混合正交状态、全局 CurrentSample/CurrentMethod/CurrentResult，以及先上线正常路径后补安全门禁。

## 9. 实施路线与产品交付检查点

下表定义产品 MVP 的 S0～S6，并归入三个产品交付检查点。研发可以并行推进，按依赖顺序验收。历史记录使用 [DP-01 实施切片](../architecture/04-verification-and-release.md#dp-01-实施切片)。例如 DP-01 S1 的独立采集证据可按实际断言复用于产品 MVP S2。

| 切片 | 最小交付 | 退出条件 |
|---|---|---|
| S0 能力与风险核验 | SDK 排他/停止/数据回取；算法 Golden Dataset；数据提交/CAS/保护；ES/模板能力审查 | 列出允许启用与禁止能力，取得关键风险实证 |
| S1 Runtime Kernel | Domain Pull、Work Ledger、Fence、有界 Worker、Wait、Recovery、必要消息与容量 | 重复派发、旧 Worker、丢 Signal、早到响应不丢责任 |
| S2 独立真实采集 | Measurement → Instrument → DeviceHost → Acquisition → ScientificData | 真实光谱可靠落地；Armed 后崩溃不盲重扫；完整性可判断 |
| S3 正式科学计算 | 冻结输入/配置、CalculationExecution、顺序 Pipeline、Processor、Artifact、结算 | 同数据不同正式计算身份；Golden Dataset 及恢复通过 |
| S4 Workflow Runtime | 固定 Plan、Scope/Node、Activation、Branch/Parallel/Join、委托、控制及输出 CAS | 两分支合法 Join/Compute；崩溃后恢复正确 |
| S5 业务组合与集合 | 真实派生、两方法采集、IterationSet/Item、TaskWorkItem、导入及正式选择 | 核心组合场景与集合 Seal/预算/并发验证 |
| S6 Reporting & 生产验收 | FormalReport、冻结证据、既有 ES/审计、可验证交付、容量及恢复强化 | 已启用正式路径的故障注入、安全及证据验收全部通过 |

### M1 — Scientific Core（S0～S3）

交付安全的独立测量与正式科学计算闭环：样品 → 方法 → 真实采集 → 原始光谱 → 正式计算。能够追溯实际参数和计算依据，支持基本独立 Task。

### M2 — Workflow Product（S4～S5）

交付可配置的核心工作流产品：设计 → 发布 → 实际执行 → 样品派生/多方法测量 → Join → 多源计算 → QC。验证 SC-A～SC-D 的核心编排行为；涉及正式报告、签署和交付的最终验收留在 M3，不在 M2 宣称已完成完整产品验收。

### M3 — Production MVP（S6）

交付专业工作台、正式报告、安全集成及生产验收。四个完整业务场景均通过，所有已启用功能通过对应门禁、故障注入及科学验证。

```mermaid
flowchart LR
    M1[Scientific Core] --> M2[Workflow Product] --> M3[Production MVP]
    UI[前端 Shell / Mock Workspace] -. 并行实施 .-> M2
    UI -. 真实 API 与安全门禁 .-> M3
```

前端基础设施及 Mock Workspace 可以从 S0/S1 并行启动，参见[前端工作台迁移](../frontend-workbench-migration.md)。各专业路径的安全、事务、恢复及数据保护随真实功能同步实现。真实 SDK 和生产数据各自提供验收证据。

## 10. MVP Definition of Done

下表定义产品级验收条件。配套检查表按相同 ID 登记实际证据。

| ID | 类别 | 通过条件 |
|---|---|---|
| DOD-01 | 业务 | 用户可通过可视化界面设计、验证、发布并运行不同工作流 |
| DOD-02 | 业务 | 同一原始样品派生两份，分别采用不同方法测量后组合计算 |
| DOD-03 | 业务 | 支持独立 Task、一次采集多次计算及历史数据重处理 |
| DOD-04 | 业务 | 支持动态批量样品、人工活动、QC 及基本报告 |
| DOD-05 | 架构 | 新增可信科学算法无须修改 Workflow Runtime |
| DOD-06 | 架构 | 新增可信业务节点无须修改 Runtime 核心状态机（在既有节点契约能力范围内） |
| DOD-07 | 架构 | 8 BC 的业务权威、Assembly 依赖及公开契约约束得到验证 |
| DOD-08 | 架构 | 工作流与独立测量共享专业测量及科学计算能力 |
| DOD-09 | 正确性 | Server 或 DeviceHost 重启后可合法恢复原执行责任 |
| DOD-10 | 正确性 | 未知仪器操作不触发盲目重扫 |
| DOD-11 | 正确性 | 重复请求及派发不产生非法重复业务事实 |
| DOD-12 | 正确性 | 输入变更与输出提交并发时不能发布错误的 Current Output |
| DOD-13 | 正确性 | 已发生采集及科学事实不因取消或失败而丢失 |
| DOD-14 | 正确性 | 实际结果、配置、数据来源及正式证据可追溯 |
| DOD-15 | 正确性 | 所有已启用路径通过对应故障注入及科学验证 |
| DOD-16 | 可用性 | 专业工作台可在单工作站独立运行 |
| DOD-17 | 可用性 | 真实测量、流程设计、执行监控可通过 UI 完成 |
| DOD-18 | 可用性 | 支持数据持久化、查询、报告和基本备份恢复 |
| DOD-19 | 可用性 | 具备必要权限、审计、异常提示及恢复入口 |

发布门禁：四个业务场景、Must 产品功能、DOD-01～19、G-01～G-08/G-10 及所有适用的条件门禁全部通过；G-09 的适用性由产品模式决定。若一个 Must 因风险无法启用，应提交范围变更或阻止发布，不能将其自行改为不适用。对于确实未启用的 Conditional 功能，必须记录禁用依据、限制及验证证据。

验收证据建议记录：测试环境/仪器型号与 SDK 版本、实际定义与配置版本、测试数据及 Golden Dataset 版本、日志/执行 ID、断言与结果、关联缺陷、责任人、复验日期。此记录形式为实施建议，不是已确定的项目管理工具或数据库模型。

## 11. 明确排除的目标

| ID | 非目标 | 不纳入首版的建设内容 |
|---|---|---|
| NG-01 | 通用 BPM 平台 | 任意业务流程、任意脚本、通用审批引擎 |
| NG-02 | 完整 LIMS | 订单、实验室资源、完整样品库存等 |
| NG-03 | 全量旧系统替代 | 全部仪器、算法、附件及历史数据迁移 |
| NG-04 | 分布式执行平台 | 微服务、集群调度、自动扩缩容、独立消息集群 |
| NG-05 | 通用低代码平台 | 任意页面设计器、插件市场、用户任意代码执行 |
| NG-06 | 高级数据生命周期 | 自动 GC、冷热迁移、复杂归档 |
| NG-07 | 完整桌面窗口框架 | 多窗口、多显示器、任意 Docking |
| NG-08 | 完整合规认证 | 设计和功能交付不能代替实际监管合规验证 |

不默认引入全面 Event Sourcing、动态插件平台、通用规则引擎或中央万能 Job 调度者。保留必要扩展边界即可，不为后续所有可能需求提前建设完整平台。

## 12. 当前阻塞项、风险与未决事项

| ID | 事项 | 处理要求与影响 |
|---|---|---|
| BL-01 | Sample 聚合目录冲突 | ADR-090/091 原始四 AR 为 Sample、PreparationOperation、SampleTable、SampleTableRow；ADR-107 后续目录又列 AnalysisTableInstance 为 AR 且一项名称缺失。需明确一致性裁决，不能只补一个名称便宣称修复 |
| BL-02 | 仪器 SDK 真实安全能力 | 核验排他、线程/SDK 约束、停止、原命令回执及数据回取；不通过不得开放相应真实操作 |
| BL-03 | 科学算法能力 | 核实复用边界、版本、数值语义与 Golden Dataset，确认首批算法及容差 |
| BL-04 | 数据库与持久化 | 明确事务、锁、CAS、唯一约束、跨资源保护及备份恢复；尚未冻结技术实现 |
| BL-05 | DeviceHost 实施 | 验证 Journal、Spool、物理 Fence、双侧核对及恢复协议 |
| BL-06 | ExpressionEngine | 核验类型、单位、True/False/Unknown/Error、缺失/集合语义及可信函数机制 |
| BL-07 | Reporting / ES | 核验现有模板与真实安全接口，确定首版产品模式、报告格式、审核和签署范围 |
| BL-08 | ADR-108 | Proposed，未批准；永久 Unknown 的例外处置仍待裁决。默认保留原责任及冲突门禁，不开放 ForceRelease / ForcedSettlement |
| BL-09 | 产品实施细节 | 确认单台仪器的型号、首批算法、导入和报告格式，以及四个场景所需的节点契约、UI 职责和独立重处理边界 |
| BL-10 | V0.4 最终冻结 | Pending；既有 ADR 继续有效，须针对实际 MVP 路径消解领域及一致性冲突 |

BL-08 并不意味着必须接受 ADR-108 才能发布：只要首版保持现有安全限制，并对未决责任提供合法核对入口，就不必引入未授权异常处置。BL-01 则需要在相关 Sample 模型及持久化实现冻结前裁决。

实现进度和 SDK、科学验证及故障注入结果按构建与路径登记到配套检查表。

## 13. 范围确认与变更治理

当前产品 MVP 采用以下范围。相关设计继续遵守已接受的 ADR。

1. Standalone、单工作站、单台真实 UV-Vis 仪器作为首版范围；多仪器集中部署保留长期架构边界。
2. SC-A～SC-D 为产品必须覆盖的四个业务场景；SC-B 为首要差异化场景。
3. 约 12 种初始节点语义，加有界纠正能力；详细 DSL/NodeTypeContract 待确认。
4. 基础校准定量、统计、QC、独立 Task、独立重处理和一种外部光谱导入格式纳入首版。
5. 可视化设计器、基础报告及工作台所列职责纳入首版；具体页面粒度不冻结。
6. 正式 ES 依实际产品模式启用；适用时必须完整验收，不得绕过。
7. M1～M3 按 §9 的产品 MVP 切片交付，按 §8 和 §10 验收。DP-01 保留原切片编号以供证据追溯。

后续领域、技术、数据库、API 和 UI 设计应以这些已确认的产品场景反向约束实施深度。未被当前场景使用的长期能力仅保留必要契约与扩展边界；不得删除已接受的领域安全语义。新增或调整 Must、条件门禁及发布范围须显式评审，不自行修改已有 ADR。

## 附录 A — 来源与效力

产品范围和发布要求以正文为准。以下架构章节提供实施和验收依据。

| 架构文档 | 查阅内容 |
|---|---|
| [系统与模块架构](../architecture/01-system-and-modules.md) | 工作站部署、模块边界、程序集装配、公开契约和依赖治理 |
| [领域与科学数据架构](../architecture/02-domain-and-scientific-data.md)和[领域与执行不变量](../architecture/12-invariants.md) | 样品身份与谱系、方法与输入冻结、执行责任和正式结果一致性 |
| [架构决策目录](../architecture/11-decision-catalog.md#影响实现的三项决策解释) | 样品聚合目录冲突及已确认的领域约束 |
| [DP-01 实施基线](../architecture/00-first-release-baseline.md) | 既有事务边界、设备交接、物理排他与恢复设计 |
| [MVP 故障验证](../architecture/04-verification-and-release.md#mvp-故障验证) | FT-01～26 的适用性、故障断言和验收证据 |
| [前端工作台架构](../architecture/13-frontend-workbench.md) | 工作区边界、文档会话、命令及实时状态投影 |

本报告及检查表新增 CAP、SC、AR、UI、G、DOD、BL、NG 等局部检查索引，只用于这两份文件之间的跟踪，不代表新 ADR、历史聚合编号或 INV。UI 索引也不等同于原有 UI-01-D01～D10 决策编号。
