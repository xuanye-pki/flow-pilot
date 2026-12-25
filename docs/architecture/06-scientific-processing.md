# 科学处理、重处理与定量

一个 CalculationExecution 表示一次正式科学计算。Pipeline 描述这一次计算内部如何得到结果，输入、版本、数值依据和完整输出共同决定其科学含义。

## 计算活动及身份

CalculationExecution 是独立正式计算根，包含实际请求引用、owner、稳定业务键、固定输入与 ProcessingConfigSnapshot、当前尝试、最终不可变 CalculationSettlement。CalculationRequest 是不可变请求依据（可先有动态绑定与未满足等待），不新增独立根；待实际依据可靠冻结后建立可执行正式计算。CalculationAttempt 是其有界内部实体。可独立于 Task/Workflow 执行。普通纯数值重试可重复执行原冻结计划，不存在物理副作用；仍必须限制尝试预算、计算资源、fencing 及唯一正式提交。

| 行为 | 身份规则 |
| ---------------- | ------------------------------------------------- |
| 重复正式业务请求 | 同规范化语义返回原请求及计算；不同语义冲突 |
| 原计算恢复 | 同 CalculationExecutionId，合法原 attempt 或新技术 attempt |
| 改科学参数、真实输入/目的后重算 | 新正式 CalculationExecution |
| 相同依据再次正式业务提交 | 新合法请求/发生身份，不能按 hash 合并 |
| Preview | 不直接建立正式 CalculationExecution |
| 缓存复用 | 新正式计算身份，明确实际 Reused 而非伪造 Computed |

候选业务键 Owner + CalculationSlot + Occurrence。Prepared / Active / Settled 生命周期，Outcome Completed / Failed / Cancelled。Prepared 已有实际冻结依据；active 包含执行、资源等待、技术重试及提交恢复。控制状态、技术结果、科学评价、动态有效性、输出提升结果不同。终态不重开。QC Fail 可为成功完成的正常科学结果。CancellationToken/Lease 失效不是计算线程已经退出的证明。

## 可信科学扩展、Pipeline 与数值行为

ScientificProcessor 是专业算法 strategy，接收固定实际输入、有效参数、数值策略、随机依据、预算，返回结果及诊断。纯科学计算禁止外部业务副作用、修改输入 Artifact、隐式查询当前可变数据、访问 SDK 及其他域 Repository。可有声明的随机性，并非数学意义上必须全确定。复杂光谱、拟合、统计用 Processor，轻量表达式复用 ExpressionEngine/FunctionRegistry，不建立新的表达式、统计及 QC 引擎。

ProcessorContract 稳定类型与版本、科学输入/输出/基数、参数、适用性、缺失数据、数值策略、确定性及并发/取消/缓存能力。ProcessorRegistry 为可信注册；区分 contract、algorithm behavior、实际实现 identity、numerical environment、schema。历史恢复不自动选择 latest；合法替换必须科学兼容且记录真实执行实现。算法修复改变数值行为不可悄悄当作旧行为。现有库实际可复用能力待核验。

```mermaid
flowchart LR
    A[Sample Spectrum] --> C[Subtract Blank]
    B[Blank Spectrum] --> C
    C --> D[Smoothing]
    D --> E[Peak Extraction]
    D --> F[Processed Spectrum]
    E --> G[Quantification]
    H[Calibration Curve] --> G
    G --> I[Concentration]
    G --> J[Diagnostics]
```

ProcessingPipeline 是单 CalculationExecution 内的纯科学 DAG。ProcessingStep 是内部实体、稳定 StepId，明确 Step + Port 数据绑定；无隐式共享可变变量；不会因为每步执行而创建 Workflow NodeExecution。禁止人工审批、动态准入、设备动作、制样及主工作流控制。需要人工选择时返回诊断给外层，由合法新科学计算消费明确选择。

MVP InlinePipeline，固定版本 PipelineTemplate 可后续独立建模；不得引用 latest。PipelineCompiler 纯校验/编译，无环、唯一 ID、完整依赖、类型/单位/基数、参数、实际公开输出、静态依赖；编译不代替实际科学适用性。CompiledProcessingPlan 不可变，固定 definition/依赖/编译器版本、公开映射。动态选择预声明管线变体，固定 selection evidence，Unknown/Error 不静默 fallback。现有线性处理映射到同一 DAG，保留原处理顺序及默认参数，不允许自动数学重排。PipelineExecutor MVP 顺序拓扑执行，独立于通用 Runtime。

### S3-01 正式色强切片

Chianti 与独立重处理均委托 Scientific Processing 的顺序管线。发布配置 `wine-colour-intensity/v1` 只接受完整正式原谱，以 nm 和吸光度在 420、520、620 nm 各取唯一有效读数；不插值、不补零。计算先以 `10 / 实际光程（mm）` 逐点归一化，再依原顺序求和。冻结配置包含原始公式、标量绑定、数值策略、Processor/引擎及所用函数修订。配置公式使用方括号变量（如 `[A420]`、`[path]`），绑定键不带括号，按序数区分大小写；函数名不加括号。新增公式应新增发布配置，不往管线或工作流 Runtime 添加专用分支。

- `POST /api/scientific-calculations` 接收 `requestId`、`artifactId`、`configId` 和 `pathLengthMm`（调用方明确提交的实际 mm 光程）。同一请求 ID 不可改原谱、配置或光程（HTTP 409）；有意重处理须用新请求 ID。此入口不创建工作流或采集。
- `GET /api/scientific-calculations/{calculationId}` 读取 `Accepted`、`Completed` 或 `Failed`、冻结输入/配置，以及成功结果与清单或失败诊断。成功计算的 `/artifact` 下载由 Scientific Data 提交并校验摘要的 JSON；失败不发布成功内容。
- 重启用已受理计算的原 ID 恢复。已提交产物优先用于原结算；未提交才按冻结版本执行，缺失实现报告诊断而非选最新版本。当前 [Server 数据库基线](../adr/0007-server-database-baseline.md)（`0005_processing.sql`）已移除旧 POC 色强表；启动迁移检测到不支持的旧库结构时会拒绝初始化，不清空或原地迁移历史数据。

### S3-02 正式色调切片

在同一 `POST /api/scientific-calculations` 入口选择 `configId: "wine-hue/v1"`，以新请求 ID 对同一份已保存的原谱计算色调。色调使用同一可信 `ExpressionProcessor` 求值 `[A420] / [A520]`；区分大小写的 `A420`、`A520` 分别绑定 420 nm、520 nm 处唯一、有限的吸光度，不读取 620 nm，不插值或补零。输出为无量纲比值（单位 `1`）。仍需提供有效的实际光程；原始及按 10 mm 归一化的读数保留为证据，归一化系数不参与比值求值。

缺失或非有限读数返回 `InvalidScientificInput`；除零或比值非有限返回 `ExpressionEvaluationFailed`。失败可按计算 ID 查询诊断，不发布正式产物。色强与色调各有独立的计算 ID 和结果清单，保留相同原谱身份和摘要以及各自冻结的公式修订、绑定与实际执行版本，不重扫或覆盖已有结果。合成原谱的已知比值验证计算和追溯，不代表真实方法验收。

## 实际输入及配置快照

- ProcessingConfigSnapshot 为每次正式计算独立冻结的有效科学依据：Method revision、实际管线/plan、参数与来源、实际算法、函数、单位与科学常量、数值/随机策略、选择证据。运行时真实环境/实现补充到 Attempt 依据，不修改原快照。MethodSnapshot 是采集事实，不得借用它替代处理快照。
- CalculationInputManifest 复用 ResolvedInputManifest 及保护协议，冻结实际 Artifact、数据/行 revision、科学量及其实际来源，允许不同 Sample/Task/Workflow/外部数据；科学资格与授权必须真实成立。集合固定成员、选择、实际数据、适用观察单位映射，不能边计算边读不断变化的候选组。
- DependencyFingerprint 比较实际动态依赖版本及资格；ComputationFingerprint 比较科学计算等价（内容、配置、算法、语义、数值/随机环境）。值 10 → 20 → 10 的不同 RowRevision 在科学等价时可复用数值但不能视为同一业务依赖。Hash 不替代权威验证或实际内容。

## 中间结果、输出及原子结算

IntermediateResult 分三层：Transient（内存）、Durable Intermediate（按需要恢复/跨进程/大数据可靠物化）、Formal Artifact（正式公开输出或受保护证据）。普通内部步骤默认不产生独立 Artifact；合法清理不能破坏受保护证据，也不承诺已清理数据完整复现。

一次正式计算可产生多输出（光谱、浓度、校准模型、残差、诊断）；数据先各自可靠写入，正式 CalculationResultManifest 整体提交，之后对应范围完整 OutputManifest CAS 提升。所需输出全部满足才成功结算；新结果可选输出缺失明确 Absent，清除旧残留而非混用版本。原子性在正式公开边界而非强制一个 blob 长事务。失败诊断/阶段结果按事实契约保留，不伪装成完整成功。Artifact commit 权威为 Scientific Data，CalculationSettlement 权威为 Scientific Processing，Task/Workflow/Reprocessing 的 CurrentOutput 各由实际范围拥有。

CalculationSettlement 固定真实输入、配置、所选合法结果 attempt（或复用依据）、结果 Manifest、证据、实际结算 outcome。旧 worker / fence 迟到结果不能夺取正式提交权；必要诊断可按事实接收。合法旧输入计算可以完成并保留事实，Current 提升则核对真实动态依赖和 CAS；拒绝提升不撤销计算。固定历史引用不随动态指针变化失效。

## 确定性、科学精度与缓存

DeterminismContract 区分 Deterministic、Seeded、EnvironmentDependent、NonDeterministic，实际保障依算法契约（可存在多个方面组合），不能以一个 IsDeterministic 表达所有。固定种子还需随机算法及必要随机状态/执行顺序；浮点归约顺序改变可能导致数值差异。实际环境、算法实现、精度、边界处理都影响可重复性。

区分 Acquisition Precision、Computational Precision、Publication Precision、Display Precision；显示舍入不改变科学值。密集数组 double 为候选默认，结合真实算法及容差验收，不统一改 decimal。NaN/Infinity、缺失、除零、溢出、空集合、奇异拟合按正式科学契约处理。绝对/相对容差、RMSE、峰值位置等按算法需求定义，不能擅自修改 QC 阈值。Traceable、Numerically Reproducible、Bitwise Reproducible 不同；无实际依赖/旧实现/数据保留不能许诺完全复现。

缓存为优化而非 AR；键需包含实际科学输入完整语义（类型、单位、坐标、信号、覆盖、来源属性如适用、顺序）、pipeline/输出契约、参数、算法版本、数值及随机依据。新正式请求仍独立计算身份，MaterializationMode Computed/Reused，缓存复用需保存源及证据、核验授权/保护/适用性和当前依赖，不虚构算法重跑。必要时新 Artifact 身份共享不可变 payload，不改旧生成者。MVP 默认不启用跨正式计算自动缓存。

## 并行、恢复及事务

Activity Parallelism（多个独立正式计算）、Pipeline Parallelism（无依赖步骤）、Algorithm Parallelism（内部数值库）是三个受共享资源预算约束的层级；避免线程及内存过度分配。MVP 多活动有界并行，单管线顺序执行，算法内部并行需真实验证；步骤并行 P1。并行须满足数据不变、依赖、算法并发能力、数值归约契约和预算。强制取消/内存/时限需宿主支持，不能凭 CancellationToken 承诺。

短计算可原冻结依据重跑，昂贵计算可通过 CalculationCheckpoint 保存完成步骤、可靠中间数据、原 inputs/config、数值/随机依据，兼容性核验后恢复；不能随意拼接不同 attempt 的正式结果。已经提交的 Artifact 或结算优先恢复原提交及通知，不重新算法计算。资源仍运行的旧线程继续纳入管理，但禁止非法迟到提交。

S3 的 Server 构建仅加载本构建的表达式解析器，不支持多解析器版本并存。升级前须结算未提交产物的旧计算，或保留可验证且兼容当前持久化结构的原执行构建及其依赖、配置和回退操作能力。恢复优先读取已提交产物；无产物且冻结实现不可用时保留原计算为 `Accepted` / `Blocked`，不以当前版本执行。恢复原执行构建后继续按原身份结算。Chianti 只在首次受理时采用部署配置；后续按运行与计算节点查询原委托并核对输入。

临时存储故障最多累计五次失败，期间按退避时间调度；预算耗尽或确认完整性故障后保留 `Accepted` / `Attention`，需要人工对账，不再占用自动队列。S3 不提供通用人工重排队入口。正式产物随实际运行的尝试身份、数值策略及实现版本一起提交；丢失响应时沿用原产物证据，不重跑以补造出处。产物丢失或损坏不改写历史 `Completed` 与原清单；查询另行表达可用性，下载分别报告缺失或损坏。已有无实际尝试证据的旧产物不使用当前构建补写。

计算以专用 PostgreSQL 会话按计算身份认领，不在读取原谱、执行公式或提交产物时持有数据库事务。结算与退避各用短事务；结算事务回滚后，可以在仍持有认领的会话上记录退避。会话丢失时释放认领，后续恢复以原计算身份优先核对已提交产物。

工作流将计算的 `Attention` 或 `Blocked` 显示为 `CalculationNeedsAttention`，保留计算 ID 和诊断。`Blocked` 在原冻结版本恢复后仍可自动登记；需要人工对账的状态不自动重排。登记前发现产物丢失或损坏时，工作流保留该计算 ID 并报告产物诊断，不将其误报为冻结输入不一致。

受理前的请求、交接及原谱读取校验失败不产生计算 ID，由提交接口直接返回诊断。通过受理后，缺少必需点、单位或光程无效、求值失败属于原计算的执行诊断，可按已分配的计算 ID 查询。

候选事务（不是物理数据库次数）：SC-TX-01 EstablishRequest，02 FreezeCalculationBasis，03 ProtectInputs，04 EstablishExecution，05 ClaimAttempt，06 StageIntermediate，07 StageResults，08 CommitArtifacts，09 SettleCalculation，10 PromoteScopeOutput，11 ReleaseTransientData，12 ReconcileCalculation。耗时计算在事务外；输入保护及实际冻结可靠衔接，保护成功但提交未知时不得超时解保护。正式计算多输出整体结算，当前提升与真实动态依据权威原子协调。

## 验证条件

需验证既有算法对线性处理顺序和默认值的兼容性，以及对齐、插值、数值边界、线程安全、取消和历史实现可用性。

## 独立重处理与预览

重处理允许用户在已经取得的真实采集数据、既有科学结果及合法外部数据上持续开发科学方法、调整处理参数及再次形成正式结果，而不重新打开原 Workflow/Task 或隐式触发物理扫描。

| 模型 | 角色与责任 |
| -------------------------- | ---------------------------------- |
| ReprocessingSession [AR] | 独立分析工作空间、实际输入引用、局部处理配置修订、输出关系、生命周期 |
| ScientificPreview | 临时计算及显示结果；不是独立正式计算根 |
| CalculationExecution | 正式提交、实际冻结依据、完整结果及证据 |
| ProcessingConfigSnapshot | 每次正式计算使用的真实参数与算法依据 |
| ArtifactReference | 指定实际科学来源及解析、保留语义 |
| Preview generation/channel | 局部交互代次；防止迟到预览覆盖最新有效显示 |

**实际业务边界。** ReprocessingSession 可从 Task、历史 Workflow 或明确选择的多份 Artifact 建立，持有独立范围及局部修改；不默认复制原始科学身份、原采集参数或原业务执行权。一个 Session 可包含多次正式 CalculationExecution 与大量非正式 Preview，但不加载全部历史计算和数据。原任务已结算时保持其终态。Session 关闭并不自动释放其他报告、当前输出、签名或历史证据的保留责任。固定历史引用不因源范围后来产生更新而成为 Stale。

- Preview 与正式计算使用同一科学执行引擎和可信 Processor/FunctionRegistry；预览拥有明确的临时正式性、输入依据和代次，不成为正式控制流、设备动作、人工确认或报告的默认依据。预览参数修改不触发正式动态输出失效。临时内容需要持续存在时按临时资源保护规则管理。
- 正式重算必须固定实际科学输入、真实局部配置和必要保护。正式计算身份、原工作流身份、历史科学数据身份相互独立；同一请求幂等恢复，新的科学目的或输入修改建立新正式执行，不复用原结算身份。
- 自动重处理只允许在受控的纯科学计算策略下，依据实际动态依赖变化触发；默认手动确认。固定输入历史结果没有自动重算义务。不得将方法变化触发成设备重扫、制样或人工活动重放。
- 当前输出提升依旧由 ReprocessingSession 或对应输出 Owner 负责，须验证实际依赖及完整 Manifest CAS；旧计算可以真实完成但不能夺取新修订输出。原历史结果与原正式证据不改写。

**多源 Spectrum 消费契约：** Spectrum 的共同科学解释由明确坐标轴、信号类型、单位、采样结构、实际覆盖和信号组决定，不只看数组形状或 ArtifactType。规则采样可由起点/步长/数量表达，非规则网格保留实际 XY；多 SignalGroup 可表达真实采集的多组信号。不同光谱的坐标对齐、单位变换、插值、外推、合并及缺失处理必须由明确科学算法及实际契约决定，不可隐式把不同采样网格按索引合并或用估计数据冒充原始实测。支持固定或动态来自不同样品、方法、Task 与 Workflow 的输入；正式运算冻结解析后的实际 Artifact 和组/范围选择。

```mermaid
flowchart LR
    A[Existing Acquisition / Imported data] --> F[Immutable Artifact]
    F --> R[ReprocessingSession]
    R --> P[Transient Preview]
    R --> C[Formal CalculationExecution]
    C --> O[Committed Result Artifacts]
    O --> S[Session OutputSlot / CAS]
```

**MVP 收敛：** 独立重处理、明确预览/正式边界、输入冻结、科学数据只读共享及正式结果提交优先；自动纯计算重处理、跨计算缓存及更复杂预览优化按需后置。预览性能不得削弱真实原始数据保存及正式科学证据保护。

## 校准、统计与质量判断

科学定量及统计均使用 统一的 CalculationExecution 和可信科学 Processor；不另建 CalibrationAggregate、QuantificationAggregate、StatisticsEngine 或专用 QC 引擎。CalibrationCurve 是 BC-07 的不可变类型化科学 Artifact；曲线拟合是具体科学计算事实，不是对可变方法配置直接赋值。

| 科学对象 | 最小语义 |
| ------------------------ | ------------------------------------ |
| CalibrationCurve | 实际拟合模型、系数、单位、适用范围、模型契约及实际来源 |
| Calibration basis | 实际标准样品/观察数据、配置、拟合方法、选择、权重及诊断依据 |
| QuantificationResult | 固定实际曲线、科学输入、计算参数、结果、单位及适用性 |
| StatisticalResult | 明确观察单位、实际成员、算法、必要权重、统计结果及诊断 |
| ResultCollectionManifest | 已冻结实际科学观察成员与数据来源；区别端口 OutputManifest |
| EvaluationRecord | 实际科学或 QC 求值依据、四值结论及必要证据 |

校准曲线的各系数必须来自同一确定的拟合结果。定量不能使用某个可变 CurrentCurve 的分散字段；建立正式 CalculationExecution 之前固定实际曲线身份及必要解释契约，验证实际类型、单位、适用范围及科学资格。超范围、奇异拟合、缺少有效标准或模型不适用等按照真实算法契约处置，不无依据自动外推、替换曲线或改变实际数据。

统计必须固定观察单位（例如物理样品、独立制样重复或明确约定的采集观察），不得因为某个样品被重复扫描更多次就隐式提高其统计权重。表行数、物理样品数、实际采集次数、Artifact 数和实际统计观察数是不同事实。分组、分层统计、加权模型、接受/排除及缺失处理均为显式科学配置及实际选择。异常值检测是算法结果，不自动产生排除决定；正式排除保留实际依据及理由。

| ScientificEvaluation | 语义 |
| -------------------- | --------------- |
| True | 已取得有效科学依据，满足条件 |
| False | 有效科学依据表明条件不满足 |
| Unknown | 当前必要事实不足，不能确认真假 |
| Error | 求值技术异常或科学契约不可满足 |

QC 轻量配置通过 ExpressionEngine/FunctionRegistry 或可信 Processor 求值；EvaluationRecord 固定实际科学值、条件配置版本及必要证据。QC False 可以是正常完成的科学结果，不直接等于技术失败。业务接受、人工覆盖、重测、报告发布与 ControlFlowDecision 是另外的真实业务决定，不改写科学判定；不可豁免条件不被普通审核权限覆盖。Unknown/Error 不自动走 False/default。实际 Branch 选择按 Workflow 契约由其所有者记录。

**必要科学诊断：** 缺失、非有限值、除零、样本不足及数值误差要按正式科学契约解释；具体校准拟合族、数值容差、统计计算定义和 Golden Dataset 须实际验证。报告展示不得代替这里的正式统计、定量或 QC。首版优先已有算法的验证与共享契约，禁止将图表或报告模板的公式变成第二科学结果权威。
