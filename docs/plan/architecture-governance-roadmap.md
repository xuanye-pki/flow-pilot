# FlowPilot 架构治理路线图

> 状态：草案 v2 · 来源：2026-12-25 三轮架构审查（项目依赖与架构测试 / 后端模块分层 / 前端模块边界）
> 审查基线：`5d97c69`；v2 增量核对：`1ebe2ae`（refactor: Enforce module layering with service interfaces），变更见 §7
> 审查范围：抽样阅读，未运行测试或构建。下文标注 **[待核实]** 的条目没有读过代码内容，只有文件大小或命名作为线索，动手前需要先确认。

## 0. 结论摘要

| 层 | 现状优势 | 最大风险 |
|---|---|---|
| 项目依赖 | 已读的项目文件里，三条硬约束都没有违规；PhoenixProtocol 只被 DeviceHost 引用 | 架构测试只检查直接引用，查不到间接依赖；DeviceHost 引用 Server 一侧的项目查不出来 |
| 后端模块 | Methods 已经形成标杆：Contracts → Application → Domain，读查询独立，有模块内的 UnitOfWork | Workflow / Measurement 的 `Application/` 是空的；业务流程放在 Postgres 实现类和一个 71 KB 的服务类里；只有 Methods 有 UnitOfWork |
| 前端 | 大量使用 OpenAPI 生成的类型；写操作防重复提交；查询重试策略合理；workbench store 只管界面状态 | 采集页面的服务端数据绕过 TanStack Query，SignalR 推送直接改写权威字段；没有安装 ESLint |

## 1. 架构约束（本路线图要守护的目标）

| 编号 | 约束 |
|---|---|
| C1 | `FlowPilot.Integrations.PhoenixProtocol` 只能被 `FlowPilot.DeviceHost` 引用（包括间接引用） |
| C2 | `FlowPilot.DeviceHost` 是独立进程，不能引用或写入 Server 的 PostgreSQL 业务库 |
| C3 | `src/Modules/` 下 8 个模块，一个模块一个程序集，默认 `internal`，跨模块只能通过 `Contracts/`，不能有循环依赖 |
| C4 | 后端各模块采用分层：Contracts / Application / Domain / Infrastructure。轻量 CQRS（UnitOfWork + 仓储 + 读查询接口）只用于写流程复杂的模块：Methods、Workflow、Instruments、Measurement、未来的 Reporting。不强加给 Samples 和 ScientificData 的存储引擎（依据 `src/Modules/README.md`） |
| C4a | 需要固定行锁顺序和原子性时，允许跨模块共享同一个 PostgreSQL 事务（`Measurement ↔ Instruments`，ADR-0005 / FT-07；`Workflow ↔ Samples`）。不能为了分层纯粹而拆开这类事务。数据库事务不能跨越 DeviceHost 通信、文件落盘或长时间计算 |
| C4b | `Contracts/` 只放接口、DTO、常量和纯值帮助方法，不能放调用内部实现的静态或具体门面类。实现通过 `<Module>Module` 注册；只有非 DI 场景需要直接创建时，才在 `<Module>Module` 上加工厂方法 |
| C5 | Minimal API Endpoint 只做"接收请求 → 调用模块对外接口 → 转换结果"，不写 SQL、业务校验或状态流转 |
| C6 | 前端：TanStack Query 保存 HTTP 权威数据；SignalR 只推预览和状态提示，收到后触发 HTTP 重新拉取；Zustand 只保存工作台和界面状态 |
| C7 | 前端 `features/*` 之间不能互相 import，共享内容走 `shared/`，或者走对方切片的唯一公开入口 |

## 2. 问题清单（三轮汇总）

优先级含义：
- **P0**：违反权威边界，或可能影响数据完整性。
- **P1**：结构缺陷，或护栏缺失。
- **P2**：一致性和可维护性问题。

### 2.1 项目依赖与架构测试

| ID | 级别 | 位置 | 问题 | 处理方式 |
|---|---|---|---|---|
| ARCH-1 | P1 | `tests/ArchitectureTests/*` | 所有检查都只解析当前项目文件里的 `ProjectReference`，不检查间接依赖。例如 Server 经 HostRuntime 间接带入 PhoenixProtocol 时，测试照样通过 | 新增规则 R1（见 §4） |
| ARCH-2 | P1 | `IntegrationBoundaryTests.DeviceHostHasZeroBusinessModuleDependencies` | 只在路径里匹配 `FlowPilot.Modules.*`。DeviceHost 引用 `FlowPilot.Server.Integration` 时查不出来，而那会间接带入使用 Npgsql 的模块 | 新增规则 R2 |
| ARCH-3 | P1 | 测试缺失 | 没有任何测试禁止 DeviceHost 一侧出现 Npgsql / Dapper | 新增规则 R2，检查 `project.assets.json` |
| ARCH-4 | P1 | `ArchitectureTests.csproj` | 只复制了 Modules 和 Hosts 的项目文件，没有复制 `src/Integrations`、`tools`；也没有引用 Server / DeviceHost 程序集 | 补充复制这些项目文件；引用 Server 程序集 |
| ARCH-5 | P2 | `ModuleBoundaryTests.ModuleNames`、`LayeredModules` | 模块名单写死，新增第 9 个模块时会被所有规则漏掉。`1ebe2ae` 新增的分层白名单 `LayeredModules` 也是写死的 | 新增规则 R3 |
| ARCH-6 | P2 | `AssertDoesNotExposeInternalsToAdapter` | `InternalsVisibleTo` 只检查了两个适配器项目 | 新增规则 R4 |
| ARCH-7 | P2 | `AssertAdapterOnlyUsesPublicModuleContracts` | Server 本身没有被检查是否只用模块的 Contracts | 新增规则 R5 |
| ARCH-8 | P2 | `ModuleBoundaryTests` | 测试要求模块完全没有项目引用，比 C3 更严 | 不算违规。如果以后允许模块直接引用其他模块的 Contracts，需要改写这条测试 |
| ARCH-9 | P1（v2 新增） | `ModuleBoundaryTests.LayeredModulesEnforceInwardStructuralDependencies` | 分层检查只看类型签名，不扫描方法体（测试注释已写明）。`1ebe2ae` 之前，`Contracts/MethodEquationPreview` 这类在方法体里调用 `Domain` 的静态门面能通过检查，说明 C4b 目前只靠人工评审守护 | 新增规则 R7 |
| ARCH-10 | P2（v2 新增） | `LayeredModules` 白名单 | 目前只有 Methods、ScientificProcessing、ScientificData（不要求 Application 层）。README 明确 Workflow、Measurement、Instruments 适用 CQRS，但它们不在白名单里 | 每完成一个模块的 BE-1 / BE-2，就把它加进 `LayeredModules`，并作为该任务的验收条件 |

### 2.2 后端模块分层

| ID | 级别 | 位置 | 问题 | 处理方式 |
|---|---|---|---|---|
| BE-1 | P0 | `Modules/Measurement/Infrastructure/MeasurementAcquisitionService.cs`（71 KB） | 模块对外的服务直接注册为这个 Infrastructure 类；`Application/` 是空的；没有 UnitOfWork；事务边界看不出来 | 先抽出 `IMeasurementUnitOfWork`，只搬 SQL、不改行为。**UnitOfWork 要能承载与 Instruments 共享的事务（C4a）**，不能拆开。再把对外服务改为由 Application 实现，内部驱动 `AcquisitionStateMachine`。`AcquisitionAdvancementWorker` 保留为运行时外壳，只把纯规则移到 Domain |
| BE-2 | P0 | `Modules/Workflow/Infrastructure/WorkflowModule.cs`、`PostgresWorkflowDefinitions.cs`、`PostgresWorkflowRuns.cs` | 同一个 Postgres 类既是 `IWorkflowDefinitions`（修改）又是 `IWorkflowRevisions`（查询），还注入了校验器 | ① 拆出 `IWorkflowReadQueries`；② 新增 `PublishWorkflowHandler`；③ 下一阶段再拆 Runs |
| BE-3 | P1 | Workflow / Measurement 持久化 | 只有 Methods 有 UnitOfWork；`PostgresWorkflowRunResults` 没有在 `WorkflowModule` 里注册 | 补 `IWorkflowUnitOfWork`，第一步只包住"写运行记录 + 写结果"；把注册收回模块。**和 Samples 共享的事务要保留（C4a）** |
| BE-4 | P1 [待核实] | `Server/WorkflowResultCoordinator.cs`、`WorkflowScanCoordinator.cs` | 疑似 Workflow 的业务流程放在了 Host 里 | 如果只是跨模块组装，移到 `Server.Integration`；如果包含状态流转，移到 `Workflow/Application` |
| BE-5 | P1 [待核实] | `Endpoints/AcquisitionEndpoints.cs`（67 KB）、`MethodEndpoints.cs`（45 KB）、`WorkflowRunEndpoints.cs`（25 KB） | 已读的 `WorkflowEndpoints.cs` 只有 6 KB 而且很薄，这三个文件大很多，是业务逻辑泄漏的高风险点；Server 本身也引用了 Dapper / Npgsql | 先搜索 `NpgsqlConnection\|QueryAsync\|ExecuteAsync\|BeginTransaction`，搜到的逻辑下沉到模块；再加规则 R6 |
| BE-5a | P1（v2 已确认） | `Endpoints/MethodProcessingPreviewEndpoints.cs` | `1ebe2ae` 的 diff 显示：接口里自己做处理链校验（步骤数、参数数上限），并判断采集是否可用（`AcquisitionState.Completed`、`SpectrumCoverageState.Full`、点数上限），再决定是否进入预览。这些是业务规则 | 移到 ScientificProcessing 的 Application 服务，例如 `PreviewRecordedSpectrumHandler`，接口只做参数绑定和结果映射 |
| BE-5b | P1（v2 已确认） | `Endpoints/WorkflowFormulaTraceEndpoints.cs` | 接口里串联了运行、修订、计算三类读取，并调用 `ICalculationEvidenceVerifier` 判断证据是否匹配（`MissingEvidence` 分支）。证据完整性判断放在 Host 里 | 移到 Workflow 的 Application 查询，例如 `GetRunFormulaTraceQuery`，返回带判定结果的读取 DTO |
| BE-6 | P2 | `Endpoints/WorkflowEndpoints.cs` | 借用了 `AcquisitionEndpoints.ApiErrorResponse` | 移到共用的 `Endpoints/ApiErrors.cs` |
| BE-7 | P2 | 三个模块的注册入口 | 注册方法和默认数据库 schema 的设置方式不统一；`AddWorkflowModule` 是空的 | 统一为 `AddXxxModule(services, XxxModuleOptions)` |
| BE-8 | P2 | `Methods/Infrastructure/MethodsModule.cs` | 注册入口里写死了仪器型号和档位的判断，型号列表还重复了一次 | 移到 Domain，改为基于 `IMethodInstrumentCatalog` 计算 |
| BE-9 | P2 | `Workflow/Domain/ChiantiWorkflow.cs`、路由 `/api/workflows/chianti` | 写死只支持一个流程，和通用工作流平台的目标冲突 | 补 Application 层时以 `workflowId` 作为参数；`chianti` 路由保留为兼容别名 |
| BE-10 | P2（v2 新增） | `ScientificProcessing/Infrastructure/PostgresScientificCalculations.cs` | 构造函数里 `ICalculationEvidenceVerifier? evidenceVerifier = null`，没传时自己 `new CalculationEvidenceVerifier()`。DI 注册已经传了实例，这个回退会掩盖漏注册 | 改为必填参数；测试里显式传入 |
| BE-11 | P2（v2 新增） | `ScientificProcessing/Infrastructure/FormulaValidationService.cs`、`CalculationEvidenceVerifier.cs` 与 `Application/*PreviewService.cs` | 同一次重构里，预览服务放在 Application，校验和证据判定放在 Infrastructure。按 README，后两者不涉及持久化，更接近 Application 或 Domain | 确认分层依据：如果只依赖 `ExpressionEngine` 等纯计算组件，就移到 Application；如果有技术原因留在 Infrastructure，在 README 里写明 |

### 2.3 前端

| ID | 级别 | 位置 | 问题 | 处理方式 |
|---|---|---|---|---|
| FE-1 | P0 | `features/measurement/useAcquisitionConsole.ts` | 服务端数据存在 `useState` 里；SignalR 推送直接改写状态、产物 ID、失败原因；只有选中项到达终态时才用 HTTP 重新拉取 | 改用 `useQuery` 和 `acquisitionQueryKeys`；SignalR 回调只做失效（`invalidateQueries`），任何一条采集到达终态都让它失效；实时光谱单独放在 `['acquisition', id, 'preview']` |
| FE-2 | P1 | `features/measurement/acquisitionApi.ts`、`useAcquisitionConsole.ts` | 直接 import 了 `../instruments/instrumentApi` | 给 instruments 增加 `index.ts` 作为唯一公开入口，对外提供 `useInstrumentsQuery()` |
| FE-3 | P1 | `features/measurement/acquisitionTypes.ts`、`acquisitionRealtime.ts` | 状态值按数组下标转换；SignalR 事件类型是手写的 | 后端统一用字符串表示枚举；把 Hub 事件的数据结构纳入 OpenAPI 生成；加契约测试 |
| FE-4 | P1 | `package.json` | 没有安装 ESLint，`check` 不包含 lint，但源码里已有 `eslint-disable` 注释 | 安装并接入规则 L1–L3（见 §4） |
| FE-5 | P1 [待核实] | `features/methods/methodEditorStore.ts`（162 KB）及几个 50–114 KB 的工作区组件 | 可能在 Zustand 里同时保存了服务端版本；90 个文件平铺在一个目录 | 核实 store 是否 import 了 API、是否保存了服务端返回的方法详情；按组件 / Hook / API 分子目录 |
| FE-6 | P2 | `features/methods/methodApi.ts` | 409 冲突时后端返回的当前草稿 `as unknown as` 强转，没有校验 | 用 zod 校验；校验失败就重新调用 `getMethod` |
| FE-7 | P2 | `methodApi.ts` 里的 `OptionalMethodCommands` | 25 个方法在类型上是可选的，生产代码都要处理"方法不存在" | 生产代码用完整类型；测试用 `createFakeMethodApi` |
| FE-8 | P2 | `useAcquisitionConsole.ts` | 一个 Hook 职责过多；直接读写 sessionStorage；写死 `'inst-phoenix-1'` 和英文审计原因 | 完成 FE-1 之后拆成 3 个 Hook；存储改走 `infrastructure/storage` |

## 3. 分阶段计划

阶段 0 只加护栏，不改业务行为。之后每个阶段都要求现有测试全部通过后才能合并。

### 阶段 0：先建护栏（目标 1 个迭代）

- [ ] 核实三条 [待核实] 线索：BE-4、BE-5、FE-5 的搜索结果整理成一个 Issue。
- [ ] ARCH-4：ArchitectureTests 补充复制 `src/Integrations/**`、`tools/**` 的项目文件，并引用 Server 程序集。
- [ ] 新增规则 R1、R2（间接依赖检查，对应 ARCH-1/2/3）。
- [ ] FE-4：安装 ESLint 和规则 L1–L3，**先设为 warn**，记录现有违规作为基线。

**验收**：
- R1 / R2 在 CI 中通过。
- 人为加一条违规依赖，例如让 HostRuntime 引用 PhoenixProtocol，测试必须失败。
- ESLint 违规基线已记录。

### 阶段 1：处理权威边界（P0）

- [ ] FE-1：采集页面迁移到 TanStack Query，SignalR 回调只做失效。
- [ ] BE-2 第 1 步：拆出 `IWorkflowReadQueries`。
- [ ] BE-1 第 1 步：抽出 `IMeasurementUnitOfWork`，只搬 SQL。
- [ ] FE-3：后端统一用字符串表示枚举，前端删除按下标转换的逻辑。

**验收**：
- 在一条**非选中**的采集到达终态后，列表显示的值来自 HTTP 响应（用测试断言）。
- Measurement 的写操作都在 UnitOfWork 内完成，并有事务测试。

### 阶段 2：后端分层对齐（P1）

- [ ] BE-1 第 2 步、BE-2 第 2/3 步：Application 层落地。
- [ ] BE-3：补 `IWorkflowUnitOfWork`，`PostgresWorkflowRunResults` 的注册收回模块。
- [ ] BE-4 / BE-5：根据阶段 0 的核实结果下沉逻辑；加规则 R6。
- [ ] FE-2：instruments 增加公开入口；ESLint 规则 L1 改为 error。
- [ ] 新增规则 R3、R4、R5、R7。
- [ ] BE-5a / BE-5b：把预览和公式追溯的判断逻辑下沉到模块（v2 新增）。

**验收**：
- 三个模块的 `Application/` 目录都不再是空的。
- 新加的架构测试全部通过。
- ESLint 规则 L1 没有违规。

### 阶段 3：一致性收尾（P2）

- [ ] BE-6 至 BE-9、FE-6 至 FE-8、ARCH-8。
- [ ] ARCH-10：`LayeredModules` 已覆盖 Methods、ScientificProcessing、ScientificData（`1ebe2ae`）。随 BE-1 / BE-2 完成，依次加入 Measurement、Workflow、Instruments。
- [ ] BE-10、BE-11。
- [ ] ESLint 规则 L2、L3 改为 error。

## 4. 护栏规则清单

### 4.1 后端架构测试（`tests/ArchitectureTests`）

| 规则 | 检查对象 | 断言 |
|---|---|---|
| R1 | 全部 `src/**`、`tools/**` 的项目文件 | 计算每个项目的全部依赖（包括间接依赖）。除 `FlowPilot.DeviceHost` 和 `DeviceHost.Tests` 外，任何项目的依赖里都不出现 PhoenixProtocol（这两个例外需要确认）。`FlowPilot.Server` 单独断言一次 |
| R2 | `FlowPilot.DeviceHost` 的全部依赖 | 不出现 `FlowPilot.Modules.*`、`FlowPilot.Server*` 项目，也不出现 `Npgsql*` / `Dapper` 包。包的检查读取 `obj/project.assets.json`，这样能覆盖 `Directory.*.props` 统一注入的包 |
| R3 | `src/Modules/*/` 目录 | 目录数等于 8；每个目录正好一个项目文件；`AssemblyName` 等于目录名；测试数据由目录生成 |
| R4 | 8 个模块程序集 | `InternalsVisibleTo` 只能给自己的测试项目 |
| R5 | `FlowPilot.Server` 程序集 | 只使用模块的公开 Contracts 类型，以及 `{Module}Module` 注册类型 |
| R6 | `FlowPilot.Server.Endpoints` 命名空间 | 不能引用 `Npgsql` 或 `Dapper` 的类型 |
| R7 | 每个模块的 `*.Contracts` 命名空间 | 不能出现包含非常量成员的公开静态类，也不能出现公开的具体类（record 除外）。这样能在类型层面拦住 C4b 说的门面类，补上"不扫描方法体"的漏洞。确实需要的纯值帮助方法，加入显式白名单 |

### 4.2 前端 ESLint（`eslint.config.js`）

| 规则 | 内容 |
|---|---|
| L1 | 用 `eslint-plugin-boundaries` 限定依赖方向：`app → workbench/features/infrastructure/shared`，`features → workbench/infrastructure/shared`（切片内部互相 import 允许），`infrastructure → shared`，`shared` 不依赖任何层 |
| L2 | 用 `no-restricted-imports` 限制 `src/features/**`：不能直接 import `@microsoft/signalr`、`openapi-fetch`；`**/http/generated/**` 只能在 `*Api.ts`、`*Types.ts` 里 import |
| L3 | `*Store.ts` 不能 import `@tanstack/react-query`、`**/*Api`、`**/infrastructure/http/**`；`src/features/**` 里用 `no-restricted-properties` 禁止 `window.sessionStorage` / `window.localStorage` |

配置示例：

```js
// eslint.config.js（片段）
// boundaries 插件的参数格式要以安装的版本为准
settings: {
  'boundaries/elements': [
    { type: 'app', pattern: 'src/app/**' },
    { type: 'workbench', pattern: 'src/workbench/**' },
    { type: 'features', pattern: 'src/features/*/**', capture: ['feature'] },
    { type: 'infrastructure', pattern: 'src/infrastructure/**' },
    { type: 'shared', pattern: 'src/shared/**' },
  ],
},
rules: {
  'boundaries/element-types': ['error', {
    default: 'disallow',
    rules: [
      { from: 'app', allow: ['workbench', 'features', 'infrastructure', 'shared'] },
      { from: 'workbench', allow: ['infrastructure', 'shared'] },
      { from: 'features', allow: ['workbench', 'infrastructure', 'shared',
        ['features', { feature: '${from.feature}' }]] },
      { from: 'infrastructure', allow: ['shared'] },
      { from: 'shared', allow: [] },
    ],
  }],
},
```

## 5. 尚未覆盖的范围

下列内容本轮没有读到，需要后续补充审查：

- 后端：Methods、Measurement、Instruments、ScientificProcessing、ScientificData、Reporting 中 6 个模块的项目文件；`Directory.Build.props` 和 `Directory.Packages.props`；`Program.cs`。
- 前端：所有 `.tsx` 组件（无法判断 UI 组件里是否混入了请求编排和数据转换）；`infrastructure/http` 和 `infrastructure/realtime` 的实现；`app/`、`shared/`；除 methods、measurement 外的另外 6 个切片。

## 6. 维护方式

- 每关闭一条问题，在 §2 对应行标注关联的 PR 编号。
- 每条护栏规则在开启前，都要先人为构造一个违规例子，确认它真的会失败。
- 每次里程碑结束时，重新运行这三轮审查，更新本文档。

## 7. 变更记录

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
