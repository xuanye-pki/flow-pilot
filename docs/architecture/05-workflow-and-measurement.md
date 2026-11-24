# 工作流定义、测量任务与运行责任

首发提供线性可配置工作流和固定批次。以下将可执行定义、运行期责任及专业测量分开；结构化分支、动态集合与子流程为扩展语义，不能据此扩大首发范围。

首发机制以[实施基线](00-first-release-baseline.md)的逐项映射为准。固定 Workflow → Task/计算/报告委托仍需幂等关联、父子控制与输出核验；不建设任意层级的通用委托、Scope 预算及动态集合平台。下文相关模型在其能力引入时重新决策，不要求首发预建表或接口。

## 层三 · 定义、作用域和专业委托

箭头表示版本固定、责任建立及委托。独立任务入口可直接启动 Task，工作流入口另有节点和作用域结算。

```mermaid
flowchart LR
  Def["WorkflowDefinition"] --> Rev["发布 Revision"]
  Rev --> Plan["冻结 ExecutionPlan"]
  Plan --> Run["WorkflowInstance"]
  Run --> Scope["ExecutionScope"]
  Scope --> Node["NodeExecution"]
  Node -->|稳定委托| Task["Measurement Task"]
  Direct["独立测量入口"] --> Task
  Task --> Item["TaskWorkItem"]
  Item --> Req["AcquisitionRequest"]
  Req -->|发生证据| Acq["Acquisition"]
```

## 定义、发布修订与可信节点

- WorkflowDefinition 是稳定逻辑目录身份；WorkflowDefinitionRevision 是完整拓扑的有界聚合。Node、Edge 为 Revision 内部实体，Port/Binding 为契约模型。Graph 是派生结构，不另建聚合。
- Revision Draft → Validated → Published → Retired；Draft/Validated 可废弃，语义修改使旧校验失效；发布后语义内容冻结，新版本 fork 原定义。并发版本、业务 revision、schema version 不混用。纯校验、内容摘要、依赖冻结、固定编译计划，UI 布局不改变科学执行语义。
- Edge 表达控制流，Binding 表达数据依赖，不隐式互相推导。目标绑定明确，端口稳定、类型与基数受约束，草稿允许不完整但不应有无法解释的悬空引用；发布严格验证。
- NodeTypeId + 精确语义版本；NodeTypeContract 固定配置 schema、端口、控制语义、能力、副作用及依赖。可信 NodeRegistry，不是运行聚合；历史契约存在、实现已安装、设计可用与运行就绪分离。不使用 latest，不默认热替换。实际实现身份与兼容依据可追溯。
- NodeExecutor 只协调专业公开操作，接收稳定执行/尝试/scope/输入/认领/模式依据；Start、Continue、Observe、Reconcile 区分，不能直接修改根状态、任意激活节点、访问 SDK 或他域 repo；执行观察不是正式结算。
- 层级 DAG + 明确结构区域。Root、BranchArm、ParallelArm、ForEachBody、LoopBody；同作用域允许一般 DAG，跨边界通过 owner 入口出口/显式映射，不允许任意回边或跨迭代共享可变变量。子流程固定传递依赖，同根实例不同调用作用域，MVP 不递归。
- Branch/Switch 求值 True/False/Unknown/Error，Unknown/Error 不走默认；持久化实际 ControlFlowDecision 和选中路径，恢复不重新决定。未选路径不生成虚假 NodeExecution。Merge/Join 按实际调用和选中范围，而不是静态节点数；不默认 AnyOf/Quorum。Loop 使用明确 While/DoWhile、上限及上一轮合法结算，业务轮次不等于技术重试。
- 发布时生成 Immutable ExecutionPlan，固定定义、节点版本、依赖、编译器及 plan hash，不在运行时无条件重新编译。动态参数、成员和合法预声明配置变化不等同改变拓扑。

**发布权。** Definition 负责定义目录及默认消费版本，Revision 负责单份拓扑与实际发布冻结；不同时拥有同一发布事实。独立草稿、校验和发布依据仍支撑其独立 AR；不预设多草稿产品规则已经确认。

## 生命周期、激活与结算

| 聚合 | 边界 |
| ---------------------------- | ----------------------------------------------- |
| WorkflowInstance | 根身份、固定 plan、RootScopeId、控制 epoch、预算、根结算；不含所有子节点 |
| ExecutionScope | 实际调用身份、准入/封闭、控制责任、作用域结算 |
| NodeExecution | 单个 scope 中逻辑节点活动身份、有限尝试预算、实际输出及局部结算 |
| IterationSet / IterationItem | 成员准入、封闭与逐项结算 |

Scope 由 WorkflowId、ParentScopeId、OwnerExecutionId、InvocationKey 确定，父 scope 和 owner node 不同；Node 唯一逻辑键以 ScopeId + NodeId 为基础，合法 occurrence 由契约定义。Attempt 是 Node 所拥有的实体，独立于 Claim/Dispatch/OperationId，历史可分表，不需加载全部。根不为每个孩子的进度递增版本。

Activation 是持久化实际激活事实，不是普通队列消息：唯一语义键、来源、目标及作用域，原子消费并建立 NodeExecution 或合法等价转交。Signal 只是唤醒；Eligibility 是派生资格；Claim 是技术认领。ControlFlowDecision 不等于 EvaluationRecord。关停时未消费合法 Activation 明确 Suppressed，不伪造执行节点。

结算不只是计数：作用域需准入封闭、合法出口、实际节点/子 scope/外部操作/输出等责任都已处置。源责任注销与后续责任建立必须原子或有可靠交接，不出现假零责任窗口。根实例消费正式 RootScopeSettlement，不直接扫描所有子对象后任意设状态。

- WorkflowLifecycle: Created / Active / Completed / Failed / Cancelled；Scope: Created / Active / Succeeded / Failed / Cancelled；Node: Pending / Active / Succeeded / Failed / Cancelled。终态不重开；无泛化 Skipped 冒充成功。Attempt: Prepared / Active / Settled，结算结果按真实证据，包括 NotExecuted。
- RunControl: Running / PauseRequested / Paused / StopRequested，StopCause 区分 Cancellation / FatalFailure；独立于生命周期。暂停关闭新的普通受理及未消费普通派发，已受理动作安全完成/停止/核对并保存事实。Paused 是真实安全静止边界，不只是 UI 状态；未知物理责任 MVP 阻止确认暂停。恢复重新核验实际资格、使用原执行身份、新控制 epoch；停止不恢复普通推进。
- DurableWaitReference 有稳定 WaitId、kind、scope/attempt、correlation、generation、deadline 等；数据、人工、外部、资源、重试等等待与派生 blocker 区分。响应早于等待注册也能通过持久化关联恢复。Worker 不长期占用等待。
- 普通开始/继续、原操作核对、安全停止、真实事实接收、必要证据提交、原责任结算是不同资格；门禁关闭不应阻止真实事实保存。RetryBudget 包含首尝试，资源等待/崩溃恢复不消耗额外科学尝试；技术重试默认原冻结依据，新实际科学目的/参数需新合法身份。未知外部操作不可因超时、预算耗尽或 Idle 被当作未执行。

## 集合与扩展控制流

- IterationSet 与 IterationItem **均为独立 AR**。Set 是一次实际 ForEach 调用的成员准入、集合封闭、整体结算权威；不包含无限成员树。Item 维护独立实际准入、执行 scope 关联和局部安全结算；不是第二个调度器。
- CandidateSet 是候选视图，不是已准入 set。Fixed 冻结源清单；大集合可分批物化，但初始化完整性确认、封闭后再派发，不把部分物化当正式范围。Dynamic 通过明确触发准入（扩展时由人工或显式事件触发），截止、预算、封闭条件声明。准入与封闭同一一致性边界。IterationSeal 固定成员版本、数目、边界、原因、证据；不可 reopen。候选行编辑/删除不抹去已准入事实。
- MemberKey = 稳定来源成员 + 明确 occurrence（replicate/method slot 等）；区分 SampleId、RowId、MemberKey、ItemId、ArtifactId。请求幂等与成员去重分别处理。同一请求不同语义冲突。成员准入原子建立 Item 和初始待执行责任；已开始成员依据实际 scope 安全结算，未开始处置须有未执行依据；不生成假 scope。
- MaxAdmittedItems 是累计准入预算，不因失败/取消/排除退款；并发成员、worker、仪器占用、技术尝试、物理预算各自独立，祖先预算不能被局部绕过。
- 暂停时可以编辑候选；只有声明且授权的适用行政手工准入可在 Paused 下发生，绝不自动派发；StopRequested 禁止新普通准入。具体默认产品行为未定。
- Barrier = 实际成员 sealed + 全部 admitted 安全 settled；正式集合消费还须选择冻结、基数、保护、科学资格及正式输出提交。FailFast/Continue/人工处置都不能忽略现存责任。空集合、Absent、Pending、科学基数不足不同。失败/取消成员仍须结算。
- AcceptanceSet 是每个实际消费者/输出的科学选择；不是 Item 全局属性，不新增统一接受聚合。保留实际候选、接受、排除及理由；异常值检测不等于排除。真实有效数据可来自失败成员，但需明确合法资格。补测及纠正通过合法新范围；封闭后不重开原 Set。保留替换关系及历史证据。
- ResultCollectionManifest 固定实际成员 key、数据引用、选择依据、来源、必要观察单位及依赖；与 OutputManifest（端口映射）不同。成员数、Artifact 数、统计观察单位不等同。增量预览版本与成员 membership revision 独立；临时增量结果不直接驱动正式分支、设备、人工、制样、报告或自适应终止。正式复用须重新验证完整契约。
- 大规模集合使用有界分页、可靠 ledger、精确唯一贡献及 sealed 范围未结算检查，不依赖异步缓存或瞬时没有活跃记录判断完成。分片优化不突破预算、封闭和去重。

**集合权威。** IterationSet 独占集合准入/封闭/整体结算；IterationItem 维护成员准入、实际 Scope 关联和成员结算（包括合法未开始处置），不拥有 Scope 内部节点调度、重试或当前输出；ExecutionScope 独占实际拓扑调用责任。三者依旧独立，不采用通用 WorkItem 聚合。

## 持久化人工活动

HumanTask 需要稳定身份、OwnerActivityReference、固定对象、响应契约、受理权限及代次；人工响应可持久化并幂等处理，实际业务权威结算后再确认任务完成。重新分派/合法重新请求先关闭旧代次；终态不重开；真实迟到签署或外部回执仍可保存，不获得旧业务提交资格。人工任务 Resolved 不等于被审核报告必然 Accepted，具体控制流依据真实业务结果。可用统一查询投影提供人工待办列表，无需中央可写任务权威。

首发人工指导节点负责图文与确认；稀释倍数等可计算的数值由样品表输入。

## 独立 Task 与工作流委托

Task（代码可用 MeasurementTask）与 MeasurementSession 为同一概念，不建立重复 Session 或一一对应 TaskExecution 聚合。Task 是一次实际专业分析任务，不是静态可反复运行定义；TaskDefinition 第一版以轻量 TaskExecutionBasis/Profile 表达版本化专业执行模式，不建设通用拓扑。

Task AR：独立 TaskId、来源（Standalone / WorkflowDelegated）、初始依据、根生命周期、RunControl、成员 Open/Sealed、业务保存及最终 TaskSettlement。TaskWorkItem AR：稳定实际成员处理责任，按 TaskId + AnalysisRowKey + 合法 Occurrence 去重；内部有界 TaskActivityRecord（ActivityKey、attempt、Operation、checkpoint、settlement），不按每次扫描创建 WorkItem 或 Workflow NodeExecution。任务根不加载全部行、采集、计算及历史。

- Task 使用 AnalysisTableInstance 初始快照 + 局部 patch；TaskSampleTable/TaskMethodBinding 是绑定角色，不是重复聚合。初始方法、当前 Task-local 配置、每次实际冻结配置分离。
- 专业成员模式：解析输入 → 物理采集或合法导入 → 科学计算/QC → 输出 → 成员结算，实际步骤按受控 Profile；不建设第二 DAG/人工等待引擎。成员准入与封闭原子，全部已准入成员安全结算及必要输出满足才可根结算。不用 UI 行状态判断真实活动完成；失败/取消不伪造成功输出。
- 首发启动前固定清单；有界批次耗尽后须核对所有成员及外部责任，才可结算。可扩展的开放任务需要明确封闭动作，已封闭集合不能重新打开。
- 新 TaskExecutor 首发复用持久化状态、事务受理、等待、事件唤醒和定期重查，以及专业测量、科学计算、输入和数据提交公开操作；通用认领/Lease 后移。不直接依赖 Workflow 领域聚合，旧 TaskExecutor 不复用。单次 AcquisitionNode/CalculationNode 可直接调用专业能力，不创建假 Task。
- TaskNode 使用稳定 DelegationId、父 NodeExecution + 合法委托槽/发生键，重复与技术恢复返回原 Task。首发父控制核验、Task 建立及父子关联在同一 PostgreSQL 事务提交。只有原任务安全结算且明确策略要求新专业任务才建立新委托发生身份。父等待可靠；子级行受理和 Arm 共同锁定父/本级控制记录，不能仅异步通知暂停。Task 成功不自动证明 TaskNode 公开端口满足。
- 生命周期 Created/Active/Settled + Outcome Completed/Failed/Cancelled，独立 RunControl、成员封闭、业务保存、锁、签名、结果有效性。首发主动暂停阻止后续派发，请求中止当前扫描，等匹配回调并可靠保存实际数据；取消/失败需真实安全结算。QC Fail、成员失败、部分采集与 Task 技术失败不同。
- Task 内部 Member/Group/Public outputs 归 Measurement；TaskNode 外层输出归 Workflow；Artifact/Calculation 事实归专业权威。Task 正式结算固定完整成员与公开 OutputManifest，不能终态后从最新 current 拼接原结果。
- Runtime Persistence、Scientific Fact Commit、Runtime Checkpoint 与 Business Save 不同；真实数据不依赖点击保存。TaskSaveRevision 不可变，Interim/Final 固定输入、配置、输出、执行状态及证据，不成为可回滚物理运行的程序快照。锁定针对明确修改范围，不阻止真实事实、必要停止和恢复；已有 ES 签署精确修订与内容，签名成功但业务 CAS 失败时保存原签名、核对原操作，不附到新内容。
- 资源委托不是 Instrument 实际占用。用户/Task/Workflow 共享实际物理权威；自动附件位置依据实际 LoadingContext，不由 UI 顺序推导。恢复原 TaskActivity/Attempt/Operation/Checkpoint，先处理已有事实提交及输出责任，不统一重新扫描。

**成员责任。** TaskWorkItem 保留独立成员 AR，限定为专业成员受理、专业活动关联、实际成员输出及结算，不承担通用 DAG、仪器 Runtime 或全量科学数据权威。其与 IterationItem 可共享准入/封闭、责任交接及可靠恢复语义，但不合并领域聚合。

## 实际采集、尝试与数据完整性

| 模型 | 角色 |
| ------------------------------- | ------------------------------------------------------ |
| AcquisitionRequest [AR] | 独立逻辑采集需要、来源策略、专业尝试预算、请求结算 |
| AcquisitionAttempt [Entity] | 请求内专业尝试，关联 OperationId、候选/实际 AcquisitionId |
| Acquisition [AR] | 一次确认发生的真实物理采集、MethodSnapshot、实际证据、数据完整性及结算 |
| MethodSnapshot | 实际采集独占不可变参数依据 |
| AcquisitionDataManifest / Chunk | 真实数据关联及可靠存储索引，不加载进 AR |
| AcquisitionRequestSettlement | PhysicalSatisfaction / ImportedSatisfaction、实际尝试、输出及证据 |

逻辑请求可有多个合法尝试，也可经有效导入满足。Attempt 不必产生 Acquisition：确认未执行无 Acquisition；实际扫描无数据仍真实发生；未知时保留候选身份及原恢复责任。AcquisitionId 可预分配，物理发生取得可信证据后才正式建立。一次 SDK 命令、数据包、XY 组、采样点数量不决定物理采集数量；MVP 一个物理采集尝试至多一独立物理采集，特殊批量命令按明确实际契约拆分。方法定义要求多次真实扫描时用独立请求槽位。恢复原数据不新增物理采集，真正补测用新的物理身份（同一未结算逻辑请求可合法新 Attempt，终态请求后新范围）。

| 正交状态 | 语义 |
| -------------------------- | ------------------------------------------ |
| RequestLifecycle | Created / Active / Settled |
| AttemptLifecycle | Prepared / Active / Settled |
| PhysicalExecutionAssertion | NotOccurred / Occurred / Unknown |
| AcquisitionLifecycle | Active / Settled（确认物理发生后建立） |
| Completeness | Complete / Partial / NoData / Undetermined |
| Integrity | Verified / Corrupted / Unverified 等实际数据健康 |
| ScientificEligibility | 按实际消费者具体契约判断 |
| OutputValidity | 作用域动态依赖语义 |

实际采集完整性由冻结 DataContract、坐标及必要信号组覆盖、可信结束依据决定，不仅总点数或结束回调。NoData 不等于未执行；Undetermined 不等于 Partial；Idle/Completed 不证明数据完整或科学可用。可靠部分数据保留，默认完整输出不接受 Partial；明确科学局部覆盖契约可允许消费（如部分光谱仍覆盖所需波长），不改变原完整性。缺失点不能补零或插值冒充实测；合法估计成为新派生 Artifact。

导入合法时满足逻辑请求且可使外层节点成功，不产生虚假本机 Acquisition/MethodSnapshot/回执/Sample。外部来源声明与可信证据区分，不合格/缺失导入不能自动回退扫描。实际采集冻结配置并关联稳定操作，观察参数差异保留实际证据。

实时显示和 Preview 可以限频、丢弃显示帧，可靠原始接收不能同步丢弃。数据块用原操作、候选/实际采集、stream、group、稳定位置和内容核验去重；同键异内容隔离冲突，乱序按实际协议重建，核对缺失而非仅最后回调；首发 SDK 只推送实时数据，断连漏点如实记录，不能宣称完整恢复。DataFinalization 可靠物化不可变 SpectrumArtifact；多组 XY 默认同一个 Spectrum，不强制拆分。真实物理发生先记录，不等待全部数据落盘才承认事实；数据、采集及请求责任各自结算。迟到历史数据作为 RecoveredDataRecord 与新恢复数据 Artifact，保留原结算及原内容，不 reopen 或原地改写。原回执结构需容许可信替代证据，不强制每个 SDK 都有完整回执。

Artifact Commit、Acquisition Settlement、Request Settlement、Output Promotion 为不同边界；真实事实不因外层 CAS/保存失败被删除。已知原数据需重取时保留实际数据与资源责任。完整恢复按 SDK R0～R4 的真实能力。

首发 Task 使用固定样品清单。对于将来允许开放增样的任务，可评估 ExplicitSeal（操作员显式封闭准入）和 BoundedBatch（按固定批次或明确条件结束）；已封闭集合保持其成员边界。
