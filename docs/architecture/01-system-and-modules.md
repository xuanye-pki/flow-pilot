# 系统与模块架构

## 基线与阅读入口

本目录记录 Flow Pilot 的业务约束、首发实现与扩展参考。实施从[首发实施基线](00-first-release-baseline.md)开始；其机制映射表逐项限定原技术方案的首发适用性，未列出的业务、安全与科学约束继续生效。专题中的通用运行时、动态集合、删除归档和集中部署方案不构成首发前置要求。

每项业务事实有唯一写入方，每个未完成的执行活动有可恢复的负责人，每份正式科学结果保存实际输入与产生依据。设计已选择不等于实测通过；标为“待裁决”的条目需要设计决定，“待实测”的条目需要设备、存储或其他组件的验证证据。

| 设计问题 | 主要依据 |
|---|---|
| 首发做什么、采用哪些机制、如何分段验证 | [首发实施基线](00-first-release-baseline.md) |
| Module Architecture：模块如何组织、装配和调用 | 本篇 |
| Domain Architecture、Scientific Data Architecture：谁拥有事实，数据怎样成为正式结果 | 领域与科学数据篇 |
| Execution、Device Integration、Distributed Coordination、Runtime Architecture：一次真实活动如何执行、停止和恢复 | 执行、运行时与设备篇 |
| Verification & Deployment Architecture：首发交付什么，怎样证明可以启用 | 验证、部署与发布篇 |

## 从一份浓度报告倒推系统边界

操作员要能回答一个具体问题：报告中某个未知样品的浓度，是用哪一次扫描、哪条曲线和哪一版参数算出来的？工作流给出执行顺序，多个专业上下文共同给出证据。从报告往回查，有四次重要的交接。

| 从哪里查 | 能查到什么 | 为什么由这里回答 |
| --- | --- | --- |
| Reporting 的 FormalReport | 实际交付的报告版本、文件和冻结的证据清单 | 重新打开旧报告，应看到当时生成的内容。打印回执只证明目标端已达到的交付阶段。 |
| 结果所属的分析作用域 → Scientific Processing | 报告实际采用的结果、CalculationExecution、实际曲线及输入修订 | 同一数据可被独立 Task 和工作流分别引用。重算产生新的计算事实，历史报告仍固定到生成时的结果。 |
| Measurement → Scientific Data | Acquisition、该次 MethodSnapshot、原始谱 Artifact、覆盖及缺口 | 第三行中止后，第四行可使用新参数。历史浓度必须沿原采集快照追溯，方法库里今天的参数回答不了这个问题。 |
| Samples、Methods、Instruments | 样品的物理身份、该分析行的字段、方法来源、仪器及原操作回执 | 样品表可被两个任务复用；行内稀释倍数可以各自修改。仪器回执和实际计算输入各有独立来源。 |

沿相反方向实施，先打通样品、方法、仪器、原谱和正式计算，再把这条专业链路交给工作流编排。框图中的箭头表示调用方使用提供方的能力；一条箭头可以是同一 Server 进程中的公开契约。

![八个限界上下文及既有安全系统](figures/context-map.svg)

### 两个入口为何共用专业操作

操作员可以从独立 Task 开始方法开发，也可以从已发布流程启动批量定量。后者的定义由 Definition 校验并冻结拓扑；Runtime 按固定定义推进节点、处理人工等待和父子委托；Data Coordination 解析该工作流作用域的实际输入并检查输出资格。三者共享节点、端口和定义版本的语言，因此放在 BC-01 内。独立 Task 及重处理也需要绑定解析和版本核验，各自拥有对应的执行和输出作用域。

当流程委托整批测量时，Workflow 负责外层节点，Measurement 的新 TaskExecutor 决定该批内部如何推进。目标架构也允许细粒度采集节点直接委托同一个专业操作。两条路径共用采集受理、设备占用、参数冻结、科学提交和结果发布，避免单次设备命令被包装成虚构的 Task，或同一行被两个调度者各派发一次。首发使用线性流程和固定样品清单。

## 产品入口与部署

操作员可以直接新建测量任务，也可以运行已发布的线性工作流。工作流可组合按批次或按行执行的人工指导、采集、计算和报告步骤。工作流设计者分别决定方法和样品表是固定绑定还是启动时选择。启动时校验选用对象与已发布契约的兼容性，并记录实际依据。首发同样支持独立任务的报告生成和历史结果追溯。

首发采用 DP-01。浏览器访问工作站上的 .NET Server。Server 以 PostgreSQL 保存权威记录，原始光谱保存在受管文件目录。独立进程 Trusted DeviceHost 是该工作站的设备 SDK 入口，可用本地 SQLite 持久化命令、回执和数据交接记录。设备由 Flow Pilot 独占控制。首发支持同型号多台仪器，全站串行测量。计算、查看历史和报告交付不因设备被占用而必须排队等候仪器。DP-02 实验室集中部署保留为后续剖面。

## 程序集与装配

Server 是模块化单体。每个业务限界上下文（BC）对应一个 C# Assembly，内部按 Contracts、Domain、Application、Infrastructure 组织。内部聚合、Repository 和 Handler 默认采用 `internal`。八个模块分别负责工作流、样品、方法、测量、仪器、科学处理、科学数据和报告。既有 Product Security 提供权限、电子签名和 Audit Trail，作为外部集成边界 EXT-01。

| 调用关系 | 对外契约的职责 |
|---|---|
| Workflow → Measurement / Scientific Processing / Reporting | 委托稳定的专业活动，查询原委托和专业结算；Workflow 自行结算外层节点 |
| Measurement → Samples / Methods / Instruments / Scientific Data | 读取行和方法依据，申请设备动作，提交实际采集内容 |
| Scientific Processing → Scientific Data | 保护固定输入，提交结果；由计算活动记录算法、配置和结算 |
| Reporting → 数据与证据所有者 / EXT-01 | 冻结报告实际输入，读取正式结果，按适用规则审核、签署与交付 |
| Instruments → DeviceHost | 发送经授权的设备操作，查询原命令、接收回执和可靠数据；Host 不直写 Server 业务库 |

模块通过公开命令、查询、稳定身份引用和必要事件协作，禁止跨域直接写 Repository。应用层可以协调同一 PostgreSQL 资源上的本地事务，业务写入仍由各自所有者执行。架构测试应约束模块可见性、公开契约及 SDK 访问路径。

**待设计。** Server 作为组合入口；模块注册签名、具体 DI 配置、公开 DTO、最终 ProjectReference 矩阵、共享 Runtime 与 DeviceHost 协议的程序集划分尚未确认。上表表示业务调用关系，不能直接生成项目引用。首个实现切片应先确定该切片用到的公开契约和可执行依赖断言。

## 层一 · 首发工作站部署

箭头表示受控调用或数据写入。仪器按全站串行规则调度。Host 保存设备侧证据，业务与科学数据的正式写入在 Server 完成。

```mermaid
flowchart LR
  User["操作员 / 浏览器"] --> Server["Server · 八个业务模块"]
  Server --> DB[("PostgreSQL")]
  Server --> Payload["受管光谱目录"]
  Server <-->|命令、回执、数据确认| Host["独立 DeviceHost"]
  Host --> Local["本地日志与暂存 · 可用 SQLite"]
  Host --> SDK["同型号仪器 SDK"]
  SDK --> A["仪器 A"]
  SDK --> B["仪器 B"]
```

## 八个架构问题的阅读路径

| 架构问题 | 从全貌进入专题 |
| --- | --- |
| 领域边界、聚合与业务不变量 | [领域与科学数据架构](02-domain-and-scientific-data.md) → [领域与执行不变量](12-invariants.md) |
| 程序集、Contracts、依赖与装配 | [系统与模块架构](01-system-and-modules.md) → [架构决策目录](11-decision-catalog.md) |
| 调度、准入、等待与恢复 | [执行、运行时与设备架构](03-execution-runtime-and-devices.md) → [跨上下文控制、提交与可靠交接](10-coordination-protocols.md) |
| 跨 BC 控制与可靠交接 | [跨上下文控制、提交与可靠交接](10-coordination-protocols.md) → [验证、部署与发布架构](04-verification-and-release.md) |
| 设备权威、SDK 与物理安全 | [仪器权威与 Trusted DeviceHost](07-trusted-devicehost.md) → [执行、运行时与设备架构](03-execution-runtime-and-devices.md) |
| 专业执行器、计算与报告 | [工作流定义、测量任务与运行责任](05-workflow-and-measurement.md) → [科学处理、重处理与定量](06-scientific-processing.md) → [报告、交付与产品安全](09-reporting-and-delivery.md) |
| 科学数据提交、保护与输出 | [领域与科学数据架构](02-domain-and-scientific-data.md) → [科学数据提交、保护与生命周期](08-artifact-lifecycle.md) |
| 部署剖面、故障门禁与首发 | [验证、部署与发布架构](04-verification-and-release.md) → [系统与模块架构](01-system-and-modules.md) |

按主题查阅决策见[架构决策目录](11-decision-catalog.md)。按稳定编号查阅业务规则见[领域与执行不变量](12-invariants.md)。

## 设计定位与核心域

工作流编排确定何时启动、等待和结算。科学数据协调确定可消费哪些输入、依据哪个修订发布当前结果。两者共同组成核心域。支撑域拥有真实科学和物理活动，身份权限、签名、审计和通知提供通用能力。

| 分类 | 子域 | 职责 |
| --- | --- | --- |
| Core | Workflow Orchestration | 定义、控制流、循环、子流程、执行状态、人工等待、委托与恢复 |
| Core | Scientific Data Coordination | 科学契约、绑定解析、依赖冻结、输出发布、有效性、跨活动数据复用 |
| Supporting | Sample Management | 物理样品、派生谱系、样品表与分析字段 |
| Supporting | Method Management | 方法配置、版本、发布及有效配置依据 |
| Supporting | Measurement | Task、真实采集、实际参数及测量生命周期 |
| Supporting | Instrument Management | 设备能力、执行占用、安全、状态及回执 |
| Supporting | Scientific Calculation | 实际科学计算、处理管线、定量、统计与重处理 |
| Supporting | Scientific Data Management | Artifact、Spectrum、内容完整性、保留与归档 |
| Supporting | Quality Control | 科学适用性、显式质量判定及接受标准 |
| Supporting | Report & Delivery | 报告生成、正式证据、导出及交付 |
| Generic | Identity & Access | 用户、身份、权限 |
| Generic | Electronic Signature | 签名机制及证据 |
| Generic | Audit Trail | 审计追踪 |
| Generic | Notification | 必要业务通知，不等同内部调度信号 |

### 子域与实现责任

图中的边表示对业务能力的贡献。同一个核心子域可以由多个上下文协作实现。

```mermaid
flowchart TB
  subgraph core["核心域"]
    W["工作流编排"]
    C["科学数据协调"]
  end
  S["样品与方法"] -->|提供输入及修订| C
  M["测量与仪器"] -->|提供采集与回执| W
  P["科学处理与质量判定"] -->|产生计算依据| C
  D["科学数据管理"] -->|提交及保护内容| C
  R["报告与交付"] -->|消费正式证据| C
  G["通用能力 · 身份、签名、审计、通知"] -.->|支持受控操作| W
  W -->|确定活动及输出作用域| C
```

### 架构方案取舍

| 方案 | 结论 | 原因 |
| --- | --- | --- |
| A：整体技术分层单体 | 不作为主要组织方式 | 容易让各域的可写实体、Repository 及生命周期混杂 |
| B：按上下文独立微服务 | 不作为第一版默认 | CP-03/05/06 等跨资源一致性及设备安全会引入更高成本，尚无独立部署收益依据 |
| C：领域模块化架构 | 已选择 | 业务权威清晰，支持本地原子协调、按需复用和渐进部署演进 |

模块化单体并不排斥客户端独立部署、专用设备 Host 或隔离 Worker；也不意味着任意跨模块共享写入。首发在工作站上分设 Server 与 DeviceHost，Worker 是否独立托管仍待选型。

## 客户端、宿主和模块装配

| 业务职责 | React + TypeScript | .NET / C# |
| --- | --- | --- |
| 工作流设计 | 图形编辑、参数表单、辅助静态提示 | 正式校验、版本、发布、固定绑定 |
| 实际执行 | 启动、暂停、继续、取消等操作请求与监控 | 权威调度、认领、状态机、实际安全结算 |
| 样品与方法 | 动态字段、方法编辑交互 | 身份、修订、有效配置、业务授权及验证 |
| 科学数据 | Spectrum 可视化、进度、非权威预览 | 实际采集、正式计算、可靠提交与保护 |
| 当前输出 | 读取投影、提示 Stale | 正式依赖、CAS、消费及输出资格 |
| 人工活动 | 输入、确认、签名交互 | 持久化等待、响应关联、权限及结算 |
| 安全与审计 | 既有安全流程所需交互、审计展示 | 调用既有系统并校验实际内容及业务权限 |
| 故障恢复 | 重连后获取权威状态 | 回执核对、持久化状态及安全恢复 |

浏览器/客户端状态不构成工作流、科学结果、设备安全或权限的权威。关闭客户端、网络断开或取消请求不等于活动已安全停止。客户端可以提供辅助校验，但服务端仍需重新验证全部相关业务契约与操作权限。实时预览数据流与正式持久化数据分离，通知不能作为恢复权威。客户端默认浏览器，按需提供桌面壳。

工作站浏览器使用 React + TypeScript；服务端使用 ASP.NET Core / C#。可选桌面壳只承载交互。集中部署时 Server 与 PostgreSQL 位于中央，Host 位于仪器工作站，各剖面共用领域契约。

```text
FlowPilot.Server                           # 含各 BC 模块 + 共享技术 Runtime
  FlowPilot.Modules.Workflow               # BC 一个 Assembly
  FlowPilot.Modules.Samples
  FlowPilot.Modules.Methods
  FlowPilot.Modules.Measurement
  FlowPilot.Modules.Instruments
  FlowPilot.Modules.ScientificProcessing
  FlowPilot.Modules.ScientificData
  FlowPilot.Modules.Reporting
  Shared Technical Runtime（程序集粒度待定）

FlowPilot.DeviceHost                       # 默认独立进程，唯一受控 SDK 入口
  DeviceAdapter / SDK Lane
  Command/Receipt Journal
  Acquisition Spool
  Host Recovery / Fencing

Browser First; Optional Desktop Shell
```

## 上下文关系与版本治理

### 层二 · DDD 上下文映射

消费模块指向提供权威能力的模块。公开业务契约可在进程内调用；设备 SDK、模板和安全系统经适配边界接入。

### 集成模式与治理

| 模式 | 使用原则 |
| --- | --- |
| Upstream / Downstream | 模型及公开契约影响方向，而非代码或消息发送方向 |
| OHS（Open Host Service） | 面向多个消费者的稳定业务服务；可为进程内接口，不强制 HTTP |
| PL（Published Language） | 明确且版本化的跨域实际业务语义 |
| Selective ACL | 仅隔离真实语义冲突；不能虚构缺失历史事实 |
| Direct Reuse | 语义一致且安全的稳定契约直接使用 |
| Shared Kernel | 仅共同治理的小范围领域模型；不共享跨域可写聚合 |
| Customer-Supplier / Partnership / Conformist | 按实际团队影响关系、共同演进及契约治理能力选择；尚未确定组织映射 |
| Adapter | 技术接口、SDK、格式差异转换；可承担部分 ACL 职责但非同义词 |

下图箭头表示消费者指向能力提供者，不是 U/D 影响方向。Product Security 横切所有受控操作。图为主要依赖，并非穷举。

```mermaid
flowchart TD
  W[BC-01 Workflow Management] --> S[BC-02 Sample]
  W --> M[BC-03 Method]
  W --> T[BC-04 Measurement]
  W --> I[BC-05 Instrument]
  W --> C[BC-06 Scientific Processing]
  W --> D[BC-07 Scientific Data]
  W --> R[BC-08 Reporting]
  T --> S
  T --> M
  T --> I
  T --> C
  T --> D
  C --> M
  C --> D
  R --> D
  W -.-> SEC[EXT-01 Product Security]
  T -.-> SEC
  M -.-> SEC
  R -.-> SEC
```

[打开矢量图 · 八个限界上下文与既有安全系统](figures/context-map.svg)

### 正式主要关系矩阵

| Upstream（提供权威能力） | Downstream（消费） | 模式 | 公开业务契约 |
| --- | --- | --- | --- |
| Sample | Workflow | OHS + PL，必要时 ACL | 样品、派生、分析输入及实际修订 |
| Method | Workflow | OHS + PL | 方法版本及配置 |
| Measurement | Workflow | OHS + PL，必要时 ACL | Task 委托、状态、采集事实、公开输出 |
| Instrument | Workflow | OHS + PL | 非采集类准备及设备资源资格 |
| Scientific Processing | Workflow | OHS + PL | 计算、判定及实际输出 |
| Scientific Data | Workflow | OHS + PL | 数据读取、提交及保护 |
| Reporting | Workflow | OHS + PL，必要时 ACL | 报告生成、交付、恢复 |
| Sample | Measurement | 公开业务契约 | 测量对象及实际分析输入 |
| Method | Measurement | OHS + PL | 有效采集参数依据 |
| Instrument | Measurement | OHS + PL | 设备动作、占用、实际回执 |
| Scientific Processing | Measurement | OHS + PL | 扫描后科学计算 |
| Scientific Data | Measurement | OHS + PL | 原始科学数据提交与保护 |
| Method | Scientific Processing | 公开业务契约 | 实际处理配置依据 |
| Scientific Data | Scientific Processing | OHS + PL | 实际输入读取、输出提交 |
| Scientific Data | Reporting | OHS + PL | 报告实际内容与证据保护 |
| Product Security | 各受控业务上下文 | 既有契约复用，按需 ACL | 用户、授权、签名、审计 |

### Published Language（PL-01～05）

| ID | 契约分组 | 关键语义 |
| --- | --- | --- |
| PL-01 | Identity & Reference | 所有者发布的身份、修订、固定或动态引用 |
| PL-02 | Scientific Data | Spectrum、Quantity、Unit、Dimension、坐标、信号、科学类型、来源、完整性、Schema 版本 |
| PL-03 | Execution | OperationId、关联、实际结果、Receipt、Unknown、恢复 |
| PL-04 | Data Coordination | PortContract、ResolvedInput、DependencyRevision、OutputManifest |
| PL-05 | Evidence & Protection | 实际冻结内容、EvidenceReference、保护依据及生命周期 |

契约由对应业务权威维护；跨域协调及保护语言由参与方共同治理。一个 Spectrum 不能因底层类型相同就视为科学兼容，必须检查波长/时间坐标、单位、信号类型 A/T/E、规则采样或显式 XY、多组数据结构、真实覆盖及适用性。同一多波长 Spectrum 不拆成多个独立 Artifact。不得为仪器动作、采集、计算、报告、节点建立丢失差异的 UniversalStatus。

### Shared Kernel 与选择性 ACL

Quantity、Unit、Dimension 可在验证一致语义后考虑共享；ArtifactId、SampleId、TaskId 等优先使用权威所有者公开的身份契约。OperationId、Revision 可统一基本表示，但业务含义由各活动决定。Spectrum 属 Scientific Data 专业模型或发布读取契约；Task、Method、SampleTable、WorkflowInstance 不作为跨域共享的可写实体。Repository、UoW、Clock、Result 等是技术基础设施，不自动成为 Shared Kernel。第一版不强制建立 SharedKernel 工程。

ACL 不替代缺失能力：没有记录的 MethodSnapshot 不能由当前方法补造，设备通信超时不能被映射为确定失败，未知历史来源不能被虚构为物理 Acquisition。适配器仅转换可证实的信息；必要时扩展上游能力，否则阻塞危险操作。

### 同步、异步与恢复

| 操作 | 语义 |
| --- | --- |
| Query | 权威读取、固定版本或明确实际状态；不得仅用过期投影作关键判断 |
| Command | 合法状态、授权、稳定操作身份、可靠提交 |
| Domain Event | 领域内已发生事实 |
| Integration Event | 稳定对外业务事实契约，不直接序列化完整领域实体 |
| Execution Signal | 唤醒调度器重新检查实际执行资格，可重建 |
| UI Notification | 进度与展示信息，可以丢弃中间更新，不作为权威 |

Task 长活动、实际设备回执、人工等待、外部交付须有持久化恢复依据。Outbox 或等价可靠机制仅用于确需投递的不可重建事实；持久化状态 + 事件唤醒为默认模式，不强制 Event Sourcing、Kafka 或 RabbitMQ。

### 版本治理

| 版本维度 | 权威 | 保留要求 |
| --- | --- | --- |
| WorkflowDefinitionRevision | Workflow | 根及子流程固定版本，可恢复 |
| NodeTypeVersion | 执行语义提供者与 Workflow 注册契约 | 节点行为语义变化显式版本化 |
| PublishedContractVersion | 契约提供者 | 破坏性变化保持兼容途径或明确阻塞 |
| DataSchemaVersion | Scientific Data | 旧科学含义与证据可解释 |
| ProcessorVersion | Scientific Processing | 真实算法及处理语义可追溯 |
| InstrumentCapabilityVersion | Instrument | 实际设备能力与命令兼容依据 |
| MethodRevision | Method | 配置版本来源明确 |

## 既有组件复用与迁移

- Reuse：使用已经能够可靠复用的现有组件。
- Extend：在可复用组件上补齐实际业务需要。
- Adapt：必要接口或领域语义转换。
- Build：自主设计并实现目标业务能力。
- Reference Only：仅表示业务知识来源，不代表运行时或代码依赖。

| 能力 | 主要策略 | 具体边界 |
| --- | --- | --- |
| Workflow Definition / Runtime / Data Coordination | B | 核心自主建设 |
| Sample / SampleTable | B + Reference | 参考旧交互、派生、动态字段；不继承旧身份模型 |
| Method | B + Reference | 配置、版本及发布重新建设；实际快照由真实活动所有者管理 |
| Measurement / Task | B + Reference | 新 Task Executor、真实采集及测量生命周期 |
| Instrument Runtime | B + A | 新建设备执行、安全占用、实际状态及恢复；适配 SDK |
| Instrument Communication SDK | R，按需 A | 已确认可复用的通信及设备调用能力；实际回执能力待审查 |
| ExpressionEngine | R，按需 E/A | 已确认可复用公式及条件运算，科学输入契约待审查 |
| Scientific Processing / ScientificProcessor | B + 部分 R | 新建科学处理业务、Pipeline、计算事实、正式输出；优先验证算法可复用性 |
| Spectrum / Artifact / Data Lifecycle | B + Reference | 新建科学身份、内容、可靠提交、保护、归档及回收 |
| Report Templates | R，按需 A | 已确认复用模板，不假定全部渲染与交付系统可复用 |
| Reporting Runtime | B + R | 新建报告业务、数据冻结、正式生成及交付；模板复用 |
| User / Permission | R，按需 A/E | 复用既有身份与授权能力 |
| Electronic Signature / Audit Trail | R，按需 A/E | 同一套既有系统；复用接口，补充业务操作及实际内容绑定契约，不重建引擎 |
| Historical Import / Migration | 按需求 B/A | 非默认全量迁移或实时双写；历史来源及缺失明确 |

R 是已明确可复用的能力方向，不等于已完成接口或源码验收；E/A 为候选工作。未确认的旧业务实现默认 B + Reference，不因为可能存在某些可复用代码就把其作为强制前置依赖。

### 科学处理与算法验证

ExpressionEngine 是组件，不是完整 Scientific Processing Context。新建实际输入解析、配置快照、科学处理步骤、正式计算与预览隔离、结果 Artifact 提交、算法版本及重处理语义。复用表达式引擎时审查集合、类型、单位、Missing/Null/Unknown/Error、扩展函数和线程限制。必要时在外部提供科学契约或扩展组件，而非创建 WorkflowExpressionEngine、独立统计/定量/QC 引擎。

建议 Golden Dataset 验收：规则/显式坐标及多组光谱、A/T/E 合法转换、光谱对齐/插值、曲线拟合、空白扣除、定量和稀释、统计观察单位、缺失值及非法输入。旧结果可作比较参考，但必须通过科学原理、单位和规定数值容差验证，而非视为天然真值。

### 数据、报告与历史兼容

科学数据从第一版使用独立 ArtifactId、不可变正式内容、来源、可靠暂存、保留型引用保护及合法回收语义。旧 Spectrum 的二维结构、规则采样与显式 XY、多组数据及真实单位作为已确认业务语义保留。

Behavioral Compatibility（行为兼容）与 Data Compatibility（数据兼容）、Runtime Compatibility（运行共存）分别确定。历史光谱可以作为合法导入数据，但不能凭空制造物理采集；只有充分证据支持的历史采集迁移才可保留原历史事实并明确身份映射。缺少实际参数或单位时明示缺失，不能用当前配置补造。原签署内容及验证依据不得被迁移改变。默认不做全量旧数据库迁移、旧 Task 运行状态迁移或长期双向同步。

报告复用模板，不预设整个旧报告引擎可直接使用。Reporting 生成时冻结实际输入、模板版本、统计成员、必要 QC 与科学证据；文件作为 Artifact 可靠保存。报告不能自行从可变当前方法重算实际科学结果。外部交付的恢复、未知及重试与报告生成不同，不触发重新扫描。

### 安全系统的真实能力

用户、权限、电子签名接口和 Audit Trail 确认可复用，签名与审计同属既有安全系统。复用现有注册及签名机制，不建立另一套 SignatureNode、签名引擎、审计平台。实际业务操作、对象、修订、签署范围及必要证据由业务域确定；安全系统提供授权、签名及审计能力。

接口可复用并不意味着已验证签名内容绑定、跨事务结算、数据锁定、历史验证和批量授权。现有产品的 ES 方法发布及 Task 业务保存签名行为继续保留；新 WorkflowDefinition 发布、审核、处置操作的具体签名粒度按实际规则确定。未验证的能力不得宣称满足 ES；对必要签名路径应限制启用直到具备可靠保证。STD 不得绕过已经存在的数据及安全保护。

## 部署改变时要重新证明什么

工作站把八个业务模块放在一个 Server 内，跨域短事务可使用同一 PostgreSQL 实例。各模块仍分别拥有自己的记录。读侧可以为样品结果表建立投影；当操作员从中选择结果做正式计算时，服务端重新检查实际输入的版本、当前性和保护。投影与通知都可以重建，唯一一次设备回执则必须可靠保留。无需为每个查询引入独立读库或为每个状态迁移实施事件溯源。

DP-02 会把 Server 和 PostgreSQL 移到中央，DeviceHost 随仪器留在工作站。SDK 的操作系统、线程及位数要求，以及同一驱动崩溃会影响哪些仪器，决定 Host 需要怎样隔离；目前没有为每台仪器固定一个进程。若以后把计算 Worker、数据存储或其他模块拆到新的事务资源，应重新证明三件事：

1. 断网或接管后，旧执行者无法提交新的受保护操作，已发生的回执和已暂存的原谱仍能交接。
2. 输入修改与当前输出更新有可证明的提交顺序，报告建立保护和存储回收之间保持互斥。
3. 旧工作站备份恢复后，可把数据库、受管文件及 Host 的较新记录对齐。操作员看到核对结果并确认后，才能继续批次。

## 工程布局示例

```text
FlowPilot/
├── FlowPilot.sln
├── Directory.Build.props
├── Directory.Packages.props
├── src/
│   ├── Hosts/
│   │   ├── FlowPilot.Server/
│   │   └── FlowPilot.DeviceHost/
│   ├── Modules/
│   │   ├── FlowPilot.Modules.Workflow/
│   │   ├── FlowPilot.Modules.Samples/
│   │   ├── FlowPilot.Modules.Methods/
│   │   ├── FlowPilot.Modules.Measurement/
│   │   ├── FlowPilot.Modules.Instruments/
│   │   ├── FlowPilot.Modules.ScientificProcessing/
│   │   ├── FlowPilot.Modules.ScientificData/
│   │   └── FlowPilot.Modules.Reporting/
│   ├── Integrations/                 # 具体 Assembly 粒度待确认
│   │   ├── ProductSecurity/
│   │   ├── ExpressionEngine/
│   │   ├── InstrumentSdk/
│   │   └── ReportTemplates/
│   ├── BuildingBlocks/               # 保持极小，内容待确认
│   └── DeviceHost.Protocol/          # 是否独立 Assembly 待确认
├── web/
│   └── flow-pilot-web/
└── tests/
    ├── Module.UnitTests/
    ├── Module.IntegrationTests/
    ├── ArchitectureTests/
    ├── Host.FunctionalTests/
    ├── DeviceHost.ContractTests/
    └── Scientific.GoldenDatasetTests/
```

目录示意不等于每个条目都已批准为独立项目。已经确定的是 8 个 BC 各自一个 Assembly；Host、Integration、Protocol、BuildingBlocks 和 Test 项目的最终拆分仍可在后续技术设计中论证。
