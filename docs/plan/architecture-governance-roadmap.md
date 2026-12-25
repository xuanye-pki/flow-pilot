# FlowPilot 架构治理路线图

> 状态：执行基线 v3（复核定稿） · 来源：2026-12-25 三轮架构审查（项目依赖与架构测试 / 后端模块分层 / 前端模块边界）、v3 评审修订及协作者反馈递归复核
> 审查基线：`5d97c69`；v2 增量核对：`1ebe2ae`（refactor: Enforce module layering with service interfaces）；v3 全量静态核对与复核定稿：`a192cfc`（变更见 §7）
> 核实范围：v3 已基于 `a192cfc` 对全部 `.csproj` 依赖图、架构测试、`Program.cs`、`FlowPilot.Server` 端点与协调器、`Instruments`/`Workflow`/`ScientificProcessing`/`ScientificData` 模块、前端 `src/test/dependencies.test.ts` / `methodEditorStore.ts` 及 `eslint-disable` / `InternalsVisibleTo` 递归检索完成静态核实；仍未运行本地构建或测试。

## 0. 结论摘要

| 层 | 现状优势 | 最大风险 |
|---|---|---|
| 项目依赖 | 全部 `.csproj` 中三条硬约束均无违规；`src/` 下仅 `DeviceHost`（及自身）引用 `PhoenixProtocol`，`tools/` 下 4 个仿真/探针工具与 `tests/` 下 4 个测试项目在显式白名单内合法依赖 | 架构测试只检查直接引用，查不到间接依赖与 `DeviceHost` 传递包；`Server.Integration` 被 ADR-0005 锁死在 S1 三模块，导致后续跨模块适配器/协调器堆积在 `FlowPilot.Server` 根目录 |
| 后端模块 | `Methods` 已形成分层标杆：Contracts → Application → Domain，读查询独立，有模块内 UnitOfWork（但 `MethodEndpoints.cs` 仍捕获 `PostgresException`） | `Workflow`、`Measurement`、`Instruments` 三个 CQRS 模块的 `Application/` 均为空；核心流程集中在 34–71 KB 的 Postgres 服务类中；仅 `Methods` 有 UnitOfWork |
| 前端 | 大量使用 OpenAPI 生成类型；写操作防重复提交；查询重试策略合理；已存在基于 Vite `parseAst` 的 `src/test/dependencies.test.ts` 守护基础依赖方向与 `fetch`/`openapi-fetch` | 采集页服务端数据绕过 TanStack Query，SignalR 推送直接改写权威字段；尚未引入 ESLint（源码与生成文件中已有 `eslint-disable` 注释，且缺少代码规范、React Hooks 与精细导入/存储属性护栏）；`methodEditorStore.ts` 162 KB 需按策略拆分 |

## 1. 架构约束（本路线图要守护的目标）

| 编号 | 约束 |
|---|---|
| C1 | `src/**` 下 `FlowPilot.Integrations.PhoenixProtocol` 只能被 `FlowPilot.DeviceHost` 引用（包括间接引用，不含其自身项目）；`tools/**` 下仅限显式白名单的协议仿真与 S0 探针工具；`tests/**` 下仅限显式白名单的设备/仿真/探针/功能测试项目（其余业务模块测试项目禁引） |
| C2 | `FlowPilot.DeviceHost` 是独立进程，不能引用或写入 Server 的 PostgreSQL 业务库 |
| C3 | `src/Modules/` 下 8 个模块，一个模块一个程序集，默认 `internal`，跨模块只能通过 `Contracts/`，不能有循环依赖 |
| C4 | 后端各模块采用分层：Contracts / Application / Domain / Infrastructure。轻量 CQRS（UnitOfWork + 仓储 + 读查询接口）只用于写流程复杂的模块：`Methods`、`Workflow`、`Instruments`、`Measurement`、未来的 `Reporting`。不强加给 `Samples` 和 `ScientificData` 的存储引擎（依据 `src/Modules/README.md`） |
| C4a | 需要固定行锁顺序和原子性时，允许跨模块共享同一个 PostgreSQL 事务（`Measurement ↔ Instruments`，ADR-0005 / FT-07；`Workflow ↔ Samples`）。不能为了分层纯粹而拆开这类事务。数据库事务不能跨越 DeviceHost 通信、文件落盘或长时间计算 |
| C4b | `Contracts/` 只放接口、DTO、常量和纯值帮助方法，不能放调用内部实现的静态或具体门面类。实现通过 `<Module>Module` 注册；只有非 DI 场景需要直接创建时，才在 `<Module>Module` 上加工厂方法 |
| C5 | Minimal API Endpoint 只做"接收请求 → 调用模块对外接口 → 转换结果"，不写 SQL、业务校验、状态流转或底层数据库异常（`PostgresException`）翻译 |
| C5a | （v3 新增，核定三条防膨胀规则）修订 ADR-0005 后，`FlowPilot.Server.Integration` 统一作为全站跨模块适配层，承载跨模块 Adapter 与 Coordinator 外壳，并须遵守三条规则：① **按模块对分子目录**（如 `Workflow_Methods/`、`Measurement_Instruments/`、`Workflow_Samples/`）；② **只能依赖各模块的公开 `Contracts/`**（及注册所需公开入口），由 R5 守护；③ **协调器只做运行时外壳**，状态流转与业务规则必须留在模块的 `Domain` 或 `Application` 内，并纳入 R7 方法体扫描。`FlowPilot.Server` 仅作为 Composition Root、Endpoints、Hubs 与宿主启动入口 |
| C6 | 前端：TanStack Query 保存 HTTP 权威数据；SignalR 只推预览和状态提示，收到后触发 HTTP 重新拉取；Zustand 只保存工作台和界面状态（编辑器本地脏草稿与 409 冲突三方对比副本作为明确例外，见 `FE-5`） |
| C7 | 前端 `features/*` 之间不能互相 import 内部文件，共享内容走 `shared/`，或者走对方切片的唯一公开入口 `src/features/*/index.ts` |

## 2. 问题清单（三轮汇总）

优先级含义：
- **P0**：违反权威边界，或可能影响数据完整性。
- **P1**：结构缺陷，或护栏缺失。
- **P2**：一致性和可维护性问题。

### 2.1 项目依赖与架构测试

| ID | 级别 | 位置 | 问题 | 处理方式 |
|---|---|---|---|---|
| ARCH-1 | P1 | `tests/ArchitectureTests/*` | 所有检查都只解析当前项目文件里的 `ProjectReference`，不检查间接依赖。例如 Server 经 HostRuntime 间接带入 PhoenixProtocol 时，测试照样通过 | 新增规则 R1（见 §4，显式区分 `src/**`、`tools/**`、`tests/**` 三类白名单） |
| ARCH-2 | P1 | `IntegrationBoundaryTests.DeviceHostHasZeroBusinessModuleDependencies` | 只在路径里匹配 `FlowPilot.Modules.*`。DeviceHost 引用 `FlowPilot.Server.Integration` 时查不出来，而那会间接带入使用 Npgsql 的模块 | 新增规则 R2 |
| ARCH-3 | P1 | 测试缺失 | 没有任何测试禁止 DeviceHost 一侧出现 Npgsql / Dapper | 新增规则 R2：通过 `ReferenceOutputAssembly="false"` 强制构建 `FlowPilot.DeviceHost` 并定位其 `.deps.json` 校验传递包（缺失即失败），同时检查 `Directory.Build.props` 防全局注入 |
| ARCH-4 | P1 | `ArchitectureTests.csproj` | 只复制了 Modules 和 Hosts 的项目文件，没有复制 `src/Integrations`、`tools`；也没有引用 Server / DeviceHost 程序集 | 补充复制 `src/Integrations/**`、`tools/**` 项目文件；引用 `FlowPilot.Server` 程序集；为 R2 添加 `FlowPilot.DeviceHost` 的 `ReferenceOutputAssembly="false"` 项目引用以保障构建顺序 |
| ARCH-5 | P2 | `ModuleBoundaryTests.ModuleNames`、`LayeredModules` | 模块名单写死，新增第 9 个模块时会被所有规则漏掉。`1ebe2ae` 新增的分层白名单 `LayeredModules` 也是写死的 | 新增规则 R3 |
| ARCH-6 | P2（v3 复核修正） | `AssertDoesNotExposeInternalsToAdapter`、`FlowPilot.Modules.ScientificProcessing.csproj`、`tests/Host.FunctionalTests/WorkflowRunApiTests.cs` | `InternalsVisibleTo` 只检查了两个适配器项目；经递归复核，`FlowPilot.Modules.ScientificProcessing.csproj` 中的 `<InternalsVisibleTo Include="Host.FunctionalTests" />` **并非无用残留**，正被 `WorkflowRunApiTests.cs` 依赖（直接调用 `new PostgresScientificCalculations(..., new SequentialPipeline([]))` 构造测试接缝） | 在阶段 2a 先为 `WorkflowRunApiTests.cs` 提供公开/受控测试接缝以解耦对 `Infrastructure` 内部类的直接实例化，再移除该 `InternalsVisibleTo` 并启用规则 R4 |
| ARCH-7 | P2 | `IntegrationBoundaryTests`（`Server.Integration` / `Server.DeviceHostAdapter`） | `OnlyRegistrationAndExplicitContractsArePublic` + R4 已在编译期阻断 `FlowPilot.Server` 触碰模块内部类型；真正需要跟进的是修订 ADR-0005 后，扩展 `IntegrationBoundaryTests` 并维持适配层仅引用模块公开 `Contracts/` | 随 `BE-4` 在阶段 2a 修订 ADR-0005 与 `IntegrationBoundaryTests`，用 R5 持续守护 `FlowPilot.Server.Integration` 与 `FlowPilot.Server.DeviceHostAdapter` |
| ARCH-8 | 观察 | `ModuleBoundaryTests` | 测试要求模块完全没有项目引用，比 C3 更严 | 不算违规，仅作观察备忘（不列入阶段待办）。若以后允许模块直接引用其他模块的 Contracts，再改写该测试 |
| ARCH-9 | P1（v2 新增，v3 修订） | `ModuleBoundaryTests.LayeredModulesEnforceInwardStructuralDependencies` | 分层检查只看类型签名，不扫描 IL 方法体（测试注释已写明）。`1ebe2ae` 之前，`Contracts/MethodEquationPreview` 这类在方法体里调用 `Domain` 的静态门面能通过检查，说明 C4b 目前只靠人工评审守护 | 新增规则 R7：改为在 `AssertLayerDependencies` 中基于 .NET 内置 `System.Reflection.Metadata` / `MethodBody` Token 解析做 IL 方法体引用扫描（零新 NuGet 包），覆盖 `Contracts`/`Domain`/`Application` 三层及 `FlowPilot.Server.Integration` |
| ARCH-10 | P2（v2 新增） | `LayeredModules` 白名单 | 目前只有 `Methods`、`ScientificProcessing`、`ScientificData`（不要求 Application 层）。README 明确 `Workflow`、`Measurement`、`Instruments` 适用 CQRS，但它们不在白名单里 | 每完成一个模块的 `BE-1` / `BE-2` / `BE-12`，就把它加进 `LayeredModules`，并作为该任务的验收条件 |

### 2.2 后端模块分层

| ID | 级别 | 位置 | 问题 | 处理方式 |
|---|---|---|---|---|
| BE-1 | P0 | `Modules/Measurement/Infrastructure/MeasurementAcquisitionService.cs`（71 KB） | 模块对外的服务直接注册为这个 Infrastructure 类；`Application/` 是空的；没有 UnitOfWork；事务边界看不出来 | 先抽出 `IMeasurementUnitOfWork`，只搬 SQL、不改行为。**`IMeasurementUnitOfWork` 必须设计为可与 `Instruments`（`BE-12`）直接复用同一共享事务载体（C4a / ADR-0005 固定行锁顺序）**，建议动工前先用简短 ADR / 设计说明统一两模块共享事务契约，避免阶段 2b 返工。阶段 2b 再把对外服务改为由 Application 实现，内部驱动 `AcquisitionStateMachine`。`AcquisitionAdvancementWorker` 保留为运行时外壳，只把纯规则移到 Domain。须在 `FLOWPILOT_TEST_POSTGRES` 下通过真实 PostgreSQL 集成/功能测试验证固定行锁顺序与共享事务 |
| BE-2 | P0 | `Modules/Workflow/Infrastructure/WorkflowModule.cs`、`PostgresWorkflowDefinitions.cs`、`PostgresWorkflowRuns.cs` | 同一个 Postgres 类既是 `IWorkflowDefinitions`（修改）又是 `IWorkflowRevisions`（查询），还注入了校验器 | ① 拆出 `IWorkflowReadQueries`；② 新增 `PublishWorkflowHandler`；③ 下一阶段再拆 Runs |
| BE-3 | P1（v3 勘误） | `Modules/Workflow/Infrastructure/PostgresWorkflowRuns.cs`（含分部类 `PostgresWorkflowRunResults.cs`） | 只有 `Methods` 有 UnitOfWork（注：v1/v2 误判 `PostgresWorkflowRunResults` 未注册，v3 核实其为 `internal sealed partial class PostgresWorkflowRuns`，已随 `PostgresWorkflowRuns` 在 `WorkflowModule.cs` 的 `AddWorkflowDefinitions` 中注册为 `IWorkflowRuns`） | 补 `IWorkflowUnitOfWork`，第一步只包住"写运行记录 + 写结果"。**和 Samples 共享的事务要保留（C4a）** |
| BE-4 | P1（v3 已核实） | `FlowPilot.Server/` 根目录（2 个协调器 + 7 个适配器，共 9 个文件：`WorkflowResultCoordinator.cs`、`WorkflowScanCoordinator.cs`、`WorkflowDependencyLookupAdapter.cs`、`ScientificCalculationAdapters.cs`、`RuntimeGateDeviceHostObserver.cs`、`MethodRevisionLookupPortAdapter.cs`、`MethodInstrumentCatalogAdapter.cs`、`WorkflowMethodReferenceReaderAdapter.cs`、`WorkflowSampleInputStoreAdapter.cs`） | `WorkflowScanCoordinator.cs` 与 `WorkflowResultCoordinator.cs` 混入了 Workflow 状态映射、10 秒提交观察窗、恢复状态判定等业务流转；因 ADR-0005 将 `Server.Integration` 锁死在 S1 三模块，后续跨模块适配器与协调器不断堆积在 `FlowPilot.Server` 根目录 | 修订 ADR-0005 与 `IntegrationBoundaryTests`，放开 `FlowPilot.Server.Integration` 为全站跨模块适配层，并同步在 ADR 中固化 C5a 三条防杂物间规则（按模块对分子目录、仅依赖公开 `Contracts/`、协调器只做运行时外壳并纳入 R7 扫描）。将上述 9 个适配器与协调器外壳统一迁入；纯状态流转与业务规则下沉至 `Workflow/Domain` 与 `Application` |
| BE-5 | P1（v3 已核实） | `Endpoints/AcquisitionEndpoints.cs`（65.9 KB）、`MethodEndpoints.cs`（44.5 KB）、`InstrumentEndpoints.cs`（36.2 KB，v3 补入）、`WorkflowRunEndpoints.cs`（24.2 KB） | 前述文件均**无直接 SQL 执行**；真正违规引用 `Npgsql` 的是两处底层异常捕获：`MethodEndpoints.cs` 中 `MapMethodApi` 的 `AddEndpointFilter` 捕获 `uq_active_method_name` 的 `catch` 块，以及 `InstrumentEndpoints.cs` 中 `AutoZero` 端点捕获 `UniqueViolation` 并调用 `ReconcileOrReplayExistingAutoZeroAsync` 的 `catch` 块。此外四个大 Endpoint 文件存在业务校验/编排泄漏与 DTO 膨胀风险 | 阶段 0 先将两处 `PostgresException` 翻译下沉至对应模块 `Infrastructure/`（保持 HTTP 状态码、错误码与响应体不变）并启用规则 R6；阶段 2b 在 `BE-4` 定好落点后再梳理四个大 Endpoint 文件，下沉业务校验与编排规则并拆分 DTO |
| BE-5a | P1（v2 已确认） | `Endpoints/MethodProcessingPreviewEndpoints.cs` | `1ebe2ae` 的 diff 显示：接口里自己做处理链校验（步骤数、参数数上限），并判断采集是否可用（`AcquisitionState.Completed`、`SpectrumCoverageState.Full`、点数上限），再决定是否进入预览。这些是业务规则 | 移到 ScientificProcessing 的 Application 服务，例如 `PreviewRecordedSpectrumHandler`，接口只做参数绑定和结果映射 |
| BE-5b | P1（v2 已确认） | `Endpoints/WorkflowFormulaTraceEndpoints.cs` | 接口里串联了运行、修订、计算三类读取，并调用 `ICalculationEvidenceVerifier` 判断证据是否匹配（`MissingEvidence` 分支）。证据完整性判断放在 Host 里 | 移到 Workflow 的 Application 查询，例如 `GetRunFormulaTraceQuery`，返回带判定结果的读取 DTO |
| BE-6 | P2（v3 补充） | `Endpoints/WorkflowEndpoints.cs`、`Endpoints/MethodEndpoints.cs` | 两文件均借用了 `AcquisitionEndpoints.ApiErrorResponse`（`MethodEndpoints.cs` 顶部通过 `using ApiErrorResponse = ...` 引入） | 移到共用的 `Endpoints/ApiErrors.cs` |
| BE-7 | P2（v3 扩展） | `Program.cs` 中全部 7 个已实现业务模块的注册入口 | 全部 7 个模块同时存在无 DB 的 `AddXxxModule()`（支持 `--export-openapi`）与含 DB 的 `AddXxxPersistence/Runtime/Definitions()` 双入口风格，命名与默认 schema 设置不统一；`AddWorkflowModule` 是空的 | 先盘清无 DB 启动（`--export-openapi`）与含 DB 运行的双阶段约束，再统一注册签名与选项对象 |
| BE-8 | P2 | `Methods/Infrastructure/MethodsModule.cs` | 注册入口里写死了仪器型号和档位的判断，型号列表还重复了一次 | 移到 Domain，改为基于 `IMethodInstrumentCatalog` 计算 |
| BE-9 | P2 | `Workflow/Domain/ChiantiWorkflow.cs`、路由 `/api/workflows/chianti` | 写死只支持一个流程，和通用工作流平台的目标冲突 | 补 Application 层时以 `workflowId` 作为参数；`chianti` 路由保留为兼容别名 |
| BE-10 | P2（v2 新增） | `ScientificProcessing/Infrastructure/PostgresScientificCalculations.cs` | 构造函数里 `ICalculationEvidenceVerifier? evidenceVerifier = null`，没传时自己 `new CalculationEvidenceVerifier()`。DI 注册已经传了实例，这个回退会掩盖漏注册 | 改为必填参数；测试里显式传入 |
| BE-11 | P2（v2 新增，v3 裁决） | `ScientificProcessing/Infrastructure/FormulaValidationService.cs`、`CalculationEvidenceVerifier.cs` | v3 核实两者直接调用 `Infrastructure/` 下的 `SequentialPipeline`、`FormulaValidator`、`ExpressionEngine`（封装第三方 `NCalc.Parser`，见 `src/Integrations/README.md`），直接迁入 `Application/` 会违反 `Application → Infrastructure` 禁令 | 确认为表达式引擎（`NCalc.Parser`）技术适配层，**保留在 `Infrastructure/`**，在 `src/Modules/README.md` 写明分层依据，不做多余端口抽象 |
| BE-12 | P1（v3 新增） | `Modules/Instruments/Infrastructure/PostgresInstrumentRuntimeService.cs`（53.9 KB）、`WorkstationInstrumentService.cs`（19 KB） | `Instruments` 属于 C4 适用轻量 CQRS 的模块，但 `Application/` 为空，运行态用例、门禁策略与持久化耦合在 54 KB 的 Postgres 服务类中 | **强依赖 `BE-1` 第 1 步确定的共享事务契约**：保留 `WorkstationInstrumentService` 运行时外壳与 `Measurement ↔ Instruments` 共享事务（C4a），抽出复用该契约的 `IInstrumentUnitOfWork`、`IInstrumentReadQueries` 与 `Application/` 用例处理器，完成后加入 `LayeredModules` |

### 2.3 前端

| ID | 级别 | 位置 | 问题 | 处理方式 |
|---|---|---|---|---|
| FE-1 | P0 | `features/measurement/useAcquisitionConsole.ts` | 服务端数据存在 `useState` 里；SignalR 推送直接改写状态、产物 ID、失败原因；只有选中项到达终态时才用 HTTP 重新拉取 | 改用 `useQuery` 和 `acquisitionQueryKeys`；SignalR 回调只做失效（`invalidateQueries`），任何一条采集到达终态都让它失效；实时光谱单独放在 `['acquisition', id, 'preview']` |
| FE-2 | P1（v3 补充） | `features/measurement/acquisitionApi.ts`、`useAcquisitionConsole.ts`、`features/methods/MethodEditorWorkspace.tsx` | 直接 import 了 `../instruments/instrumentApi`（`MethodEditorWorkspace.tsx` 顶部通过 `import type` 引入 `AutoZeroInstrumentRequest`、`AutoZeroInstrumentResponse`） | 给 `instruments` 增加 `index.ts` 作为唯一公开入口，对外提供 `useInstrumentsQuery()` 及所需公开类型；同步更新 `src/test/dependencies.test.ts` 的 `featureEntries` 白名单 |
| FE-3 | P1（v3 独立排期） | `OpenApiSetup.cs`、SignalR Hub 配置、`features/measurement/acquisitionTypes.ts`、`acquisitionRealtime.ts` | 后端 HTTP 与 SignalR 是两套独立 JSON 序列化配置且均未开启字符串枚举；前端按数组下标转换状态值，SignalR 事件类型是手写的 | **阶段 1b 独立 PR 全站一次性切换**（不与阶段 1 的 `FE-1`/`BE-1` 同批合并）：在 HTTP Minimal API（`OpenApiSetup.cs` `ConfigureHttpJsonOptions`）与 SignalR（`AddSignalR().AddJsonProtocol(...)`）同时全局启用 `JsonStringEnumConverter`，把 Hub 事件结构纳入 OpenAPI 生成。上线前必须完成三项核查：① 持久化 JSON（写操作回执、幂等重放响应体、计算产物/provenance、`method_snapshot_json` 等）是否存有数字枚举及兼容性；② 除 Web 前端外的调用方（Wails `desktop/` 外壳、仿真/探针工具、功能测试）是否写死数字枚举；③ 人工逐项审查 `pnpm api:export` / `pnpm api:check` 全部 OpenAPI 差异，删除按下标转换逻辑并补齐 HTTP + SignalR 契约测试 |
| FE-4 | P1（v3 复核修正） | `web/flow-pilot-web/package.json`、`src/test/dependencies.test.ts` | 仓库尚未安装 ESLint，`check` 不包含 lint，但源码与生成文件中已有 `eslint-disable` 注释（`useAcquisitionConsole.ts` 初始化与 SignalR 生命周期 `useEffect` 前的 `react-hooks/exhaustive-deps`、`SpectrumChart.tsx`、`generated/schema.d.ts`）。目前已有基于 Vite `parseAst` 的 `src/test/dependencies.test.ts` 守住基础依赖方向与 `fetch`/`openapi-fetch`，但缺少代码规范、React Hooks 与精细导入/存储属性检查 | 验证与 `typescript@7.0.2` / `react@19.3.1` / `vite@8.3.8` 兼容后引入 ESLint 并接入 L1–L3 与 React/代码规范规则；**过渡期保留 `dependencies.test.ts` 作为硬门禁**，待阶段 3 L1–L3 升为 `error` 且通过负例单测确认完整覆盖其全部断言（含 `fetch()`、`openapi-fetch`、动态 `import()`、`type`-only `import`、re-export、跨切片公开入口与层级方向）后退役 `dependencies.test.ts` |
| FE-5 | P1（v3 已核实） | `features/methods/methodEditorStore.ts`（162 KB）及几个 50–114 KB 的工作区组件 | 已确认 store 引用了 `MethodApiClient` / `WavelengthScanMethodDetail`，并保存 `detail`、`localBase`、`serverDraft`；90 个文件平铺在一个目录 | 区分于 `FE-1` 机械替换：**保留编辑器本地脏草稿与 409 冲突三方对比副本（`localBase` vs `serverDraft`）在编辑器会话 store 中**，仅将列表/只读服务端缓存查询剥离到 TanStack Query，并按组件 / Hook / API 拆分子目录与子模块 |
| FE-6 | P2 | `features/methods/methodApi.ts` | 409 冲突时后端返回的当前草稿 `as unknown as` 强转，没有校验 | 用 zod 校验；校验失败就重新调用 `getMethod` |
| FE-7 | P2 | `methodApi.ts` 里的 `OptionalMethodCommands` | 25 个方法在类型上是可选的，生产代码都要处理"方法不存在" | 生产代码用完整类型；测试用 `createFakeMethodApi` |
| FE-8 | P2 | `useAcquisitionConsole.ts` | 一个 Hook 职责过多；直接读写 sessionStorage；写死 `'inst-phoenix-1'` 和英文审计原因 | 完成 `FE-1` 之后拆成 3 个 Hook；存储改走 `infrastructure/storage` |

## 3. 分阶段计划

阶段 0 以建立护栏为主，允许**不改变外部行为的前置迁移**（例如将数据库异常翻译下沉到模块 `Infrastructure/`，须保证 HTTP 状态码、错误码与响应体不变）。之后每个阶段均要求既有测试全部通过后才能合并。

### 阶段 0：先建护栏（目标 1 个迭代）

- [ ] 梳理 4 个大 Endpoint 文件的业务校验清单与 `methodEditorStore.ts` 拆分清单，整理为执行 Issue。
- [ ] 不改变行为的前置迁移：将 `MethodEndpoints.cs`（`uq_active_method_name` 捕获）与 `InstrumentEndpoints.cs`（`AutoZero` 的 `UniqueViolation` 捕获）两处 `PostgresException` 翻译下沉至对应模块 `Infrastructure/`（`BE-5` 前置项），保留原有 HTTP 状态码、错误码与响应体契约。
- [ ] `ARCH-4`：ArchitectureTests 补充复制 `src/Integrations/**`、`tools/**` 项目文件，引用 `FlowPilot.Server` 程序集，并添加 `FlowPilot.DeviceHost` 的 `ReferenceOutputAssembly="false"` 项目引用以保证 `.deps.json` 构建顺序。
- [ ] 新增规则 R1、R2、R6。
- [ ] `FE-4`：验证 `typescript@7.0.2` / `react@19.3.1` / `vite@8.3.8` 兼容性后安装 ESLint 和规则 L1–L3，**先设为 warn**，记录现有违规基线；保留 `src/test/dependencies.test.ts` 作为硬门禁。

**验收**：
- R1 / R2 / R6 在 CI 中通过。
- 人为加违规依赖（如让 HostRuntime 引用 PhoenixProtocol、在 Endpoint 捕获 `PostgresException`、移除 `FlowPilot.DeviceHost.deps.json`）时对应测试必须失败。
- 前置 `PostgresException` 下沉后，相关端点既有测试（HTTP 状态码、错误码与响应体）全部通过。
- ESLint 违规基线已记录，且 `src/test/dependencies.test.ts` 继续通过。

### 阶段 1：处理权威边界（P0）

- [ ] `FE-1`：采集页面迁移到 TanStack Query，SignalR 回调只做失效。
- [ ] `BE-2` 第 1 步：拆出 `IWorkflowReadQueries`。
- [ ] `BE-1` 第 1 步：先与 `BE-12` 对齐 `Measurement ↔ Instruments` 共享事务契约（简短 ADR / 设计说明），再抽出 `IMeasurementUnitOfWork`（只搬 SQL，事务形态可直接被 `Instruments` 复用）。

**验收**：
- 在一条**非选中**的采集到达终态后，列表显示的值来自 HTTP 响应（用测试断言）。
- Measurement 的写操作都在 UnitOfWork 内完成，`IMeasurementUnitOfWork` 的事务载体形态经设计确认可被 `Instruments`（`BE-12`）复用而无需返工；在设置 `FLOWPILOT_TEST_POSTGRES` 的真实 PostgreSQL 集成/功能测试中验证 ADR-0005 固定行锁顺序与跨模块共享事务通过。

### 阶段 1b：`FE-3` 全站枚举字符串化（独立 PR，与阶段 1 隔离合并）

- [ ] 完成 3 项前置核查：① 持久化 JSON（写操作回执、幂等重放响应体、计算产物/provenance、`method_snapshot_json`）枚举存储格式与反序列化兼容性；② 非 Web 调用方（Wails `desktop/` 外壳、仿真/探针工具、功能测试）中的数字枚举断言；③ 列出所有受影响端点与 Hub 事件。
- [ ] 在 HTTP Minimal API（`OpenApiSetup.cs` `ConfigureHttpJsonOptions`）与 SignalR（`AddSignalR().AddJsonProtocol(...)`）同步全局启用 `JsonStringEnumConverter`，Hub 事件纳入 OpenAPI 生成。
- [ ] 执行 `pnpm api:export` / `pnpm api:generate`，人工逐项审查 OpenAPI 差异，全量更新前端调用方并删除按下标转换逻辑。

**验收**：
- 持久化 JSON 与非 Web 调用方兼容核查结论已记录于 PR 说明。
- `pnpm api:check`、HTTP + SignalR 枚举契约测试及全量前后端相关测试通过。

### 阶段 2a：先定跨模块边界与代码落点（P1）

- [ ] `BE-4`：修订 ADR-0005（固化 C5a 三条防杂物间规则）与 `IntegrationBoundaryTests`，放开 `FlowPilot.Server.Integration` 为全站跨模块适配层，将 `FlowPilot.Server` 根目录现有 9 个适配器与协调器外壳按模块对分子目录迁入；纯状态流转与业务规则下沉至模块。
- [ ] `ARCH-6`：为 `tests/Host.FunctionalTests/WorkflowRunApiTests.cs` 提供公开/受控测试接缝以解耦对 `PostgresScientificCalculations` 与 `SequentialPipeline` 的内部引用，再移除 `FlowPilot.Modules.ScientificProcessing.csproj` 中的 `<InternalsVisibleTo Include="Host.FunctionalTests" />`。
- [ ] 新增/升级规则 R4、R5（覆盖扩展后的 `Server.Integration`）。

**验收**：
- ADR-0005 修订已合入，9 个适配器与协调器外壳已按模块对分子目录迁入 `FlowPilot.Server.Integration`。
- `WorkflowRunApiTests.cs` 通过且不再引用 `ScientificProcessing.Infrastructure`。
- R4、R5 及更新后的 `IntegrationBoundaryTests` 全部通过。

### 阶段 2b：各模块 Application 层与接口逻辑下沉（P1）

- [ ] `BE-1` 第 2 步、`BE-2` 第 2/3 步、`BE-12`（`Instruments` 分层重构，复用阶段 1 确定的共享事务契约）：`Measurement`、`Workflow`、`Instruments` 三个 CQRS 模块的 `Application/` 层全部落地。
- [ ] `BE-3`：补 `IWorkflowUnitOfWork`，**保留 `Workflow ↔ Samples` 共享事务（C4a）**。
- [ ] `BE-5`（4 个大 Endpoint 文件剩余业务规则下沉与 DTO 拆分）、`BE-5a`、`BE-5b`。
- [ ] `FE-2`：`instruments` 增加 `index.ts` 公开入口，迁移 `measurement` 与 `methods/MethodEditorWorkspace.tsx` 引用并同步更新 `src/test/dependencies.test.ts`；ESLint 规则 L1 改为 `error`。
- [ ] 新增/升级规则 R3、R7（IL 方法体元数据引用扫描，同时覆盖 `LayeredModules` 与 `FlowPilot.Server.Integration`）。

**验收**：
- `Measurement`、`Workflow`、`Instruments` 三个模块的 `Application/` 目录都不再为空，并已加入 `LayeredModules`。
- 新加/升级的架构测试（含 R3 与覆盖 `Server.Integration` 的 R7 IL 扫描）全部通过。
- ESLint 规则 L1 没有违规。

### 阶段 3：一致性收尾与护栏收敛（P2）

- [ ] `BE-6` 至 `BE-11`（`BE-11` 为在 `src/Modules/README.md` 写明表达式引擎适配层依据）、`FE-5`（按编辑器草稿例外策略拆分）、`FE-6` 至 `FE-8`。
- [ ] `ARCH-10`：确认 `LayeredModules` 完整覆盖 `Methods`、`ScientificProcessing`、`ScientificData`、`Measurement`、`Workflow`、`Instruments`。
- [ ] ESLint 规则 L2、L3 改为 `error`；通过负例单测确认 ESLint 已完整覆盖 `src/test/dependencies.test.ts` 的全部断言（`fetch()`、`openapi-fetch`、动态 `import()`、`type`-only `import`、re-export、跨切片公开入口与层级方向）后，退役 `dependencies.test.ts`。

## 4. 护栏规则清单

### 4.1 后端架构测试（`tests/ArchitectureTests`）

| 规则 | 检查对象 | 断言 |
|---|---|---|
| R1 | 全部 `src/**`、`tools/**`、`tests/**` 的项目文件 | 计算每个项目的传递项目依赖。`src/**` 下仅 `FlowPilot.DeviceHost`（及 `PhoenixProtocol` 自身）允许出现 `PhoenixProtocol`；`tools/**` 下仅显式白名单（`FlowPilot.InstrumentSimulator`、`FlowPilot.InstrumentSimulator.Cli`、`FlowPilot.S0Probe`、`FlowPilot.S0Probe.Cli`）允许出现；`tests/**` 下仅显式白名单（`DeviceHost.Tests`、`FlowPilot.InstrumentSimulator.Tests`、`FlowPilot.S0Probe.Tests`、`Host.FunctionalTests`）允许出现。`FlowPilot.Server` 单独断言传递依赖零出现 `PhoenixProtocol`、`InstrumentSimulator`、`S0Probe` |
| R2 | `FlowPilot.DeviceHost` 的全部依赖 | 传递项目依赖不出现 `FlowPilot.Modules.*`、`FlowPilot.Server*`。`ArchitectureTests.csproj` 通过 `<ProjectReference Include="../../src/Hosts/FlowPilot.DeviceHost/FlowPilot.DeviceHost.csproj" ReferenceOutputAssembly="false" />` 强制 MSBuild 先构建 `FlowPilot.DeviceHost` 而不污染编译引用，并通过构建目标将对应 `$(Configuration)/$(TargetFramework)` 下的 `FlowPilot.DeviceHost.deps.json` 复制到测试输出目录（**找不到 `.deps.json` 时测试必须直接失败，禁止跳过或退回只检查 `.csproj`**）。解析 `.deps.json` 断言传递包不出现 `Npgsql*` / `Dapper`，并校验 `Directory.Build.props` 不全局注入这两类包 |
| R3 | `src/Modules/*/` 目录 | 目录数等于 8；每个目录正好一个项目文件；`AssemblyName` 等于目录名；测试数据由目录生成 |
| R4 | 8 个模块程序集 | `InternalsVisibleTo` 只能给自己的测试项目（在阶段 2a 解除 `WorkflowRunApiTests.cs` 对 `ScientificProcessing.Infrastructure` 的依赖后启用） |
| R5 | `FlowPilot.Server.Integration`、`FlowPilot.Server.DeviceHostAdapter` 程序集 | 仅依赖业务模块公开的 `Contracts/` 类型及 `{Module}Module` 注册类型（`FlowPilot.Server` 对模块内部的隔离已由 `OnlyRegistrationAndExplicitContractsArePublic` + R4 在编译期保证） |
| R6 | `FlowPilot.Server.Endpoints` 命名空间 | 不能引用 `Npgsql` 或 `Dapper` 的类型 |
| R7 | 已加入 `LayeredModules` 的模块 `Contracts`/`Domain`/`Application` 三层及 `FlowPilot.Server.Integration` | 在 `ModuleBoundaryTests.AssertLayerDependencies` 中使用 .NET BCL 内置 `System.Reflection.Metadata` / `MethodBody` Token 解析进行 **IL 方法体元数据引用扫描**（零新 NuGet 包），拦截方法体（含 `record`、接口、静态类）对禁入命名空间及 `Dapper`/`Npgsql`/`Microsoft.AspNetCore` 的隐式调用，同时守护 `Server.Integration` 协调器外壳不绕过公开契约，且不误杀 `ScientificData.Contracts.SpFormat` 现有 6 个合法 `public sealed class`（2 个异常类 + 4 个 `.sp` 模型类） |

### 4.2 前端 ESLint（`eslint.config.js`）

| 规则 | 内容 |
|---|---|
| L1 | 用 `eslint-plugin-boundaries` 限定依赖方向，**显式放行 `src/features/*/index.ts` 作为跨切片唯一公开入口**：`app → workbench/feature-public/features/infrastructure/shared`，`workbench → infrastructure/shared`，`features → workbench/infrastructure/shared/feature-public`（以及同切片内部），`infrastructure → shared`，`shared` 不依赖任何层 |
| L2 | 用 `no-restricted-imports` 限制 `src/features/**`：不能直接 import `@microsoft/signalr`、`openapi-fetch`；`**/http/generated/**` 只能在 `*Api.ts`、`*Types.ts` 里 import；同时禁止在 `src/infrastructure/http/**` 之外直接调用全局 `fetch()`（含 `window.fetch` / `globalThis.fetch`），确保与退役前的 `src/test/dependencies.test.ts` 等价 |
| L3 | `*Store.ts` 不能 import `@tanstack/react-query`、`**/*Api`、`**/infrastructure/http/**`（`methodEditorStore.ts` 在 `FE-5` 拆分前按基线过渡）；`src/features/**` 里用 `no-restricted-properties` 禁止 `window.sessionStorage` / `window.localStorage` |

配置示例：

```js
// eslint.config.js（片段）
// 安装时须以实际版本核对 boundaries 插件匹配优先级（确保 feature-public 先于 features 匹配），
// 并验证与 typescript@7.0.2 下 type-only import / 动态 import() / re-export 的拦截等价性。
settings: {
  'boundaries/elements': [
    { type: 'app', pattern: 'src/app/**' },
    { type: 'workbench', pattern: 'src/workbench/**' },
    { type: 'feature-public', pattern: 'src/features/*/index.{ts,tsx}', mode: 'full', capture: ['feature'] },
    { type: 'features', pattern: 'src/features/*/**', capture: ['feature'] },
    { type: 'infrastructure', pattern: 'src/infrastructure/**' },
    { type: 'shared', pattern: 'src/shared/**' },
  ],
},
rules: {
  'boundaries/element-types': ['error', {
    default: 'disallow',
    rules: [
      { from: 'app', allow: ['workbench', 'feature-public', 'features', 'infrastructure', 'shared'] },
      { from: 'workbench', allow: ['infrastructure', 'shared'] },
      { from: ['features', 'feature-public'], allow: [
        'workbench', 'infrastructure', 'shared', 'feature-public',
        ['features', { feature: '${from.feature}' }],
      ] },
      { from: 'infrastructure', allow: ['shared'] },
      { from: 'shared', allow: [] },
    ],
  }],
},
```

## 5. 尚未覆盖的范围

下列内容本轮尚未逐行审查或实测，需后续补充：

- 后端：各模块内部完整实现细节与 SQL 锁序逐行审计；持久化 JSON 中数字枚举分布排查（阶段 1b 前置项）。
- 前端：所有 `.tsx` 组件（无法判断 UI 组件里是否混入了请求编排和数据转换）；`infrastructure/http` 和 `infrastructure/realtime` 源码；`app/`、`shared/`；除 `methods`、`measurement` 外的另外 6 个切片源码。
- 运行态：尚未在本地运行构建、架构测试、前端检查或设置 `FLOWPILOT_TEST_POSTGRES` 的真实数据库测试。

## 6. 维护方式

- 每关闭一条问题，在 §2 对应行标注关联的 PR 编号。
- 每条护栏规则在开启前，都要先人为构造一个违规例子，确认它真的会失败。
- 每次里程碑结束时，重新运行这三轮审查，更新本文档。

## 7. 变更记录

### v3（全量静态核对 `a192cfc`、评审修订及协作者反馈复核定稿）

基于 `a192cfc` 完成静态核实、6 项核心决策确认，以及针对协作者反馈的递归复核修订：

**协作者反馈复核与定稿调整**

- **撤回 `FE-4` 错误勘误**：上一轮在 Windows PowerShell 5.1 中使用 `Select-String -Path '...\**\*.ts'` 未做深层递归，漏检了已有注释。经 `Get-ChildItem -Recurse` 复核确认，`useAcquisitionConsole.ts`（`react-hooks/exhaustive-deps`）、`SpectrumChart.tsx` 与 `generated/schema.d.ts` 中**确实存在 `eslint-disable` 注释**，已恢复客观表述。
- **修正 `ARCH-6` 误判并移至阶段 2a**：经递归复核，`tests/Host.FunctionalTests/WorkflowRunApiTests.cs` 确实引用 `FlowPilot.Modules.ScientificProcessing.Infrastructure` 并直接构造 `PostgresScientificCalculations` 与 `SequentialPipeline`。`InternalsVisibleTo("Host.FunctionalTests")` 并非无用残留，需先解耦测试接缝再移除并启用 R4。
- **独立 `FE-3` 为阶段 1b**：避免全站 `JsonStringEnumConverter` 切换与阶段 1 的 `FE-1`/`BE-1` 同批合并，并补充持久化 JSON 兼容、非 Web 调用方与 OpenAPI 人工逐项审查 3 项上线前必查项。
- **拆分阶段 2 为阶段 2a / 阶段 2b**：先完成 `BE-4`、ADR-0005 修订、`ARCH-6`、R4/R5 定边界与代码落点（2a），再执行各模块 `Application/` 层落地与大 Endpoint 下沉（2b），避免下沉代码二次搬迁。
- **明确 `BE-1` 与 `BE-12` 共享事务契约依赖**：阶段 1 抽出 `IMeasurementUnitOfWork` 时须确保事务载体可直接被 `Instruments`（`BE-12`）复用，防止阶段 2b 返工。
- **补齐 `Server.Integration` 防杂物间 3 条规则（`C5a` / `BE-4` / `R7`）**：按模块对分子目录、仅依赖公开 `Contracts/`、协调器只做运行时外壳并纳入 R7 IL 方法体扫描。
- **明确 `C1` / `R1` 的 `tests/**` 白名单与 `R2` 的 MSBuild 前提**：`R1` 补入 4 个合法依赖 `PhoenixProtocol` 的测试项目；`R2` 写明使用 `ReferenceOutputAssembly="false"` 项目引用及复制 `FlowPilot.DeviceHost.deps.json`（缺失即失败）。
- **细微修正**：阶段 0 明确允许不改变外部行为的前置迁移；§0 措辞改为“全部 `.csproj` 中”；正文去除易过时行号改用“文件 + 符号名”；`BE-6` 补入 `MethodEndpoints.cs`。

**v3 初稿已确认的 6 项核心决策与事实核对**

- 引入 ESLint（兼容验证 `typescript@7.0.2` / `react@19.3.1` / `vite@8.3.8`）；`src/test/dependencies.test.ts` 过渡期保留为硬门禁，覆盖全部断言后退役。
- 放开 `FlowPilot.Server.Integration` 为全站跨模块适配层（迁入 `FlowPilot.Server` 根目录现有 9 个适配器与协调器外壳）。
- `FE-3` 采用全站 HTTP + SignalR 同步全局启用 `JsonStringEnumConverter`（已移至阶段 1b 独立 PR）。
- `R7` 改为基于 .NET 内置 `System.Reflection.Metadata` / `MethodBody` Token 解析的 IL 方法体引用扫描（零新 NuGet 包），不误杀 `ScientificData.Contracts.SpFormat` 现有 6 个合法具体类。
- `BE-11` 保留 `FormulaValidationService` 与 `CalculationEvidenceVerifier` 在 `Infrastructure/` 并在 `src/Modules/README.md` 写明分层依据。
- 勘误 `BE-3`（`PostgresWorkflowRunResults` 为 `PostgresWorkflowRuns` 分部类已注册）；更新 `BE-5`（补入 `InstrumentEndpoints.cs`，确认 4 个大 Endpoint 文件无直接 SQL）；扩展 `BE-7` 至全部 7 个模块；新增 `BE-12`（`Instruments`）；补齐 `FE-2`（`MethodEditorWorkspace.tsx`）与 `FE-5`（保留草稿/409 副本例外）；修复 L1 放行 `src/features/*/index.ts` 与 L2 `fetch()` 等价约束；`ARCH-8` 移出阶段待办。

### v2（核对提交 `1ebe2ae`）

这次提交只改了后端模块和架构测试。前端、`IntegrationBoundaryTests`、所有 `.csproj` 都没有改。

**已推进**

- ScientificProcessing 把原来放在 `Contracts/` 的静态门面（`MethodEquationPreview`、`SpectralFilterPreview`、`FormulaValidation`、`CalculationEvidence.MatchesVersionBasis`）改成接口加 internal 实现，通过 `AddScientificProcessingModule` 注册。
- ScientificData 把 `SpSpectrumCodec` 从 `Contracts/` 移到 Infrastructure，改为 internal，并提供 `ScientificDataModule.CreateSpSpectrumCodec()` 工厂方法。
- 分层检查从只针对 Methods 推广为 `LayeredModules` 白名单（Methods、ScientificProcessing、ScientificData）。Contracts 层还新增禁止依赖 Dapper / Npgsql / AspNetCore。
- `src/Modules/README.md` 写明了 CQRS 适用范围、可以共享的跨模块事务、外部 I/O 不能放进数据库事务、协调器和后台 worker 保留为外壳。

**本文档的调整**

- 约束：C4 按 README 限定适用范围；新增 C4a（允许的共享事务）、C4b（Contracts 里不放门面）。
- 已有条目：BE-1、BE-3 的建议补充了"保留共享事务"的要求；ARCH-5 补充提到 `LayeredModules` 也是写死的。
- 新增条目：
  - BE-5a、BE-5b：这次 diff 让我看到了两个 Endpoint 的部分代码，确认里面有业务判断。
  - ARCH-9、ARCH-10、BE-10、BE-11、规则 R7。
- 阶段 3 的"推广分层检查"改为按模块逐个加入白名单。

**未受影响、保持不变**

ARCH-1 至 ARCH-4、ARCH-6 至 ARCH-8、BE-2、BE-4、BE-6 至 BE-9，以及全部 FE 条目（前端本次没有改动）。

**待确认**

我没有在本地编译或运行测试。新增测试是否全部通过，请以 CI 结果为准。
