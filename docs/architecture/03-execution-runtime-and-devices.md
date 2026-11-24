# 执行、运行时与设备架构

## 一次批量测量

1. **启动。** 独立测量入口和工作流中的测量委托共用 Measurement 的 TaskExecutor。Workflow 的 NodeExecutor 只推进编排节点。启动前固定样品清单和顺序，记录实际方法依据，校验流程需要的字段和端口。配置的人工指导显示图文并等待授权确认。按批次指导确认一次，逐样指导将确认关联到具体行。
2. **采集。** Measurement 冻结当前行的采集参数，向 Instruments 申请真实设备操作。全站最多一台仪器执行测量。Instruments 检查实际占用、设备资格与控制代次，持久化操作意图和即将下发的命令，再经独立 DeviceHost 调用 SDK。设备调用在数据库事务外执行。
3. **接收数据。** SDK 逐点或分块推送，附采样点或数据块起始序号。Host 按原操作、信号组与采样位置可靠暂存。重复同内容只记一次，同位置异内容保留并隔离冲突。Host 移交数据，Server 核验内容并登记原始光谱。Host 收到可靠接收确认后才可清理其唯一副本。首发设备只能实时推送，断连期间漏收的点标明缺口，不从后续扫描补入。
4. **科学处理。** 行内处理随行执行。涉及多个样品的步骤在配置的组结束后执行。正式计算使用冻结的输入、算法和配置，由 PipelineExecutor 调用版本明确的 ScientificProcessor。算法负责计算，计算活动负责结算，输出作用域所有者决定结果能否成为当前值。报告模板只展示正式结果。
5. **报告与交付。** 操作员可从独立任务或工作流结果手动出报告，工作流也可配置自动报告节点。生成时冻结模板、实际输入和证据。按产品模式或实验室配置决定审核、签署和正式交付资格。文件导出和软件内打印分别记录实际目标、报告版本和交付结果。打印回执丢失时先核对原作业，避免重复打印。打印成功的具体证据范围待适配验证。

## 操作员看到的控制行为

| 场景 | 业务行为 |
|---|---|
| 扫描中主动暂停 | 请求停止当前扫描。收到与原操作匹配的停止或结束回调并确认实际结果后，进入可换样状态。中止的行标为已取消，保留原参数和实际数据。如果扫描先自然完成，保留完成事实。 |
| 暂停调参并继续 | 新参数快照只对本批所有尚未扫描的行生效。操作员手动保存才能形成方法库新版本。对被中止的行不重扫，从下一行继续；手动进样须确认已换样，自动进样须确认到达该行对应槽位。 |
| 行内计算失败 | 保留光谱和失败原因，停在下一行之前。操作员可以结束批次，或保留失败记录并明确继续；物理结果未知时继续限制冲突扫描。 |
| 标准组结束 | 按方法要求自动选择可用标准点，记录用点和排除依据。缺少必需点时在首个未知样品前停下。操作员可明确选择“只采谱，继续本批”，此后保留原谱并标记未定量。 |
| 已选曲线后调参 | 重新核验方法规定的适用条件。满足时继续定量；不满足时提示原因，可选择适用曲线、重新测标准品或只采谱。系统不按来源仪器限制曲线使用。 |
| 工作站重启 | 自动找回原批次、行、仪器与未结算操作。明确的行边界也要等操作员确认后才继续测量。扫描途中崩溃时先核对原操作、设备安全与部分数据，不能用操作员的继续请求替代设备证据。 |

### 操作员暂停第三行后继续批次

图中的“第三行”和“第四行”是操作员看到的顺序。命令、回执和快照都按稳定的行标识与操作标识关联，避免显示顺序变化造成错配。

```mermaid
sequenceDiagram
    actor U as 操作员
    participant T as Measurement
    participant I as Instruments 与 DeviceHost
    U->>T: 第三行扫描中请求暂停
    T->>I: 按原操作标识请求停止
    alt 原扫描已确认中止
        I-->>T: 停止回执与实际数据覆盖
        T->>T: 第三行结算为取消，保存已收数据
    else 原扫描先自然完成
        I-->>T: 原操作自然完成的证据
        T->>T: 按真实结果结算第三行
    else 原结果未知或设备未安全
        I-->>T: 保留原操作的核对责任
        T-->>U: 显示待核对，阻止换样与下一次扫描
    end
    opt 已确认可安全继续
        U->>T: 修改参数并继续
        T->>T: 仅更新本批全部尚未扫描行的参数依据
        alt 人工进样
            T-->>U: 提示更换第四行的样品
            U->>T: 确认已换样
        else 自动进样
            T->>I: 移至第四行对应槽位
            I-->>T: 确认实际到位
        end
        T->>I: 冻结第四行实际参数并申请新的扫描
    end
```

[打开矢量图 · 第三行扫描中暂停、调参并换样](figures/pause-and-change-sample.svg)

## 调度、持久化与跨域交接

领域记录拥有实际执行责任。共享 Work Ledger 维护候选索引、Claim、租约、Fence 与派发关联。调度器从领域状态发现工作，通知加速唤醒，恢复扫描找回丢失的通知。Worker 有界地推进一段工作，持久化检查点或 Wait 后释放执行槽。等待记录有稳定身份、关联键和代次，即使人工响应先于等待通知到达，也能重查并只消费一次。

Claim 表示技术认领。各领域在自己的 Admission 门禁激活 Fence，并在实际受理和受保护提交处核验当前 Fence、控制许可与业务版本。旧 Worker 的状态写入必须被拒绝，可信迟到回执仍可保全。资源预算、Worker 容量与仪器占用各有所有者。租约过期可以触发接管核对，不能据此释放仪器。

| 边界 | 一致性及失败恢复 |
|---|---|
| 父节点 → 专业子活动 | 父节点先持久化稳定委托和未决责任。子活动按委托身份幂等受理，父节点记录子活动身份并等待其结算。应答丢失查原委托，不能创建第二个测量任务。 |
| 父暂停 → 子受理 | 提升控制代次、关闭普通受理，跟踪已发未确认许可。已受理的子活动进入持久化控制屏障，直至安全停止或核对。无活跃 Worker 不能单独证明整批已暂停。 |
| 域内提交 → 必要通知 | 优先使用同一 PostgreSQL 资源中的短事务；必要的可靠通知与提交同事务写入 Outbox，消费端幂等处理。可重建的唤醒提示允许从领域状态重新发现。 |
| Server → 物理操作 | 区分 Worker Fence、仪器占用及 AuthorityEpoch、SDK 真实访问排他。Host 持久化原命令可能已调用的窗口，追加回执和数据；应答丢失核对原 OperationId，禁止盲目重放。 |
| 活动 → 数据与输出 | 数据先可靠提交，再确认正式引用和专业结算，最后由输出所有者核验依赖并更新当前输出。保护与删除互斥，签名绑定实际内容与修订。外层结算失败保留已发生事实。 |

**待设计与验证。** Ledger 认领与领域 Fence 激活的确切事务、父级暂停与子级准入的并发顺序、Host 可信会话与接管协议、原操作关联及日志耐久性均需可验证实现。长期未知时维持原责任和冲突限制，强制释放或强制结算尚未批准。

## 运行时的十三项架构选择

| ID | 已选机制 | 正式语义 | 明确非目标 |
| --- | --- | --- | --- |
| D01 | Domain Coordinators + Shared Technical Runtime | Workflow、Measurement、ScientificProcessing、Instrument 各有专业协调/状态权威，复用技术机制 | 中央 UniversalJob 业务调度者 |
| D02 | Domain-Authoritative Work + Lightweight Work Ledger | 业务责任由领域持久化；Ledger 保存发现索引、Claim/Fence/Dispatch 技术协调 | 队列/Ledger 充当业务生命周期权威 |
| D03 | Domain Pull + Signal + RecoveryScanner | 领域提供可重建工作发现；通知加速；周期扫描纠错 | 只依赖中心 Queue |
| D04 | Domain-Owned Admission Fence | 领域 Gate 仲裁实际受理与受保护提交；Ledger Fence 通过可靠激活握手生效 | Lease TTL 作为最终业务许可或物理停止证明 |
| D05 | Shared Worker Runtime + Capability Lanes | 有界 Work Turn、按能力路由、必要时隔离长计算；等待后释放 Worker | Workflow/Task 长期绑定 Worker/线程 |
| D06 | Domain-Owned Wait + Shared Wake Coordination | 稳定 WaitId/Correlation/Generation；领域判断满足；技术层重查和唤醒 | 中央 Wait 结算权威 |
| D07 | Shared Recovery Coordination + Domain Reconcilers | Scanner 发现、派发；各专业域核对原责任、事实与安全 | 中央 Recovery Manager 统一决定外部效果 |
| D08 | Hierarchical Control Gates + Durable Barriers | ControlEpoch、父子许可、Pause 实际静止屏障；Stop 保留既有责任 | 异步缓存状态直接授权新物理操作 |
| D09 | Domain Budgets + Shared Resource Governor + Professional Exclusivity | 业务预算、技术容量与 Instrument 物理独占三权分离 | 通用 Semaphore 代表设备真实占用 |
| D10 | Shared Delegation Protocol + Domain-Owned Child | 稳定委托、父子受理、等待、结算消费；Child 专业状态独立 | 第二个中央跨域工作流引擎 |
| D11 | Server-Authoritative Operation + Durable DeviceHost | Server 业务权威，Host SDK/物理 Fence/Journal/Spool/Receipt 可信代理，双侧对账 | 无持久化的即时 SDK Proxy |
| D12 | Local ACID + Targeted Outbox/Inbox + Durable Recovery | 本地短事务；按需可靠消息；跨资源受保护许可和专业恢复 | 普遍 Exactly-once、纯最终一致性修复危险提交 |
| **D13** | **Correctness-Gated Vertical MVP** | **S0～S6 按真实业务链路实施；每条启用路径必须满足安全与一致性门禁** | 先覆盖功能，之后补 Fencing/证据/恢复 |

## 受保护的执行与责任

| 索引 | 规范化架构约束 | 验证重点 |
| --- | --- | --- |
| R-01 Single Business Authority | 每项领域事实只有一个写入与专业结算权威；技术协调可共享 | 跨 BC Repository 不直接写，专业状态无第二副本 |
| R-02 Durable Responsibility | 已成立的未结算 Activation/Work/Wait/Delegation/Operation 均有持久化 Owner 或可靠交接 | 崩溃不丢责任、不出现假零窗口 |
| R-03 Claim ≠ Admission | Claim/Dispatch 成功不表示实际专业受理；最终受理核验当前 Domain Fence、控制、版本、预算 | 旧 Worker 写入被拒；重复消息不创建新专业活动 |
| R-04 Epoch Separation | ControlEpoch、Claim Fence、Instrument AuthorityEpoch、HostSession 和 Attempt 分离 | Pause/接管不能自动推导设备安全 |
| R-05 Real Evidence Survives Staleness | 旧执行者提供的真实可信 Receipt/Chunk 可以保全；旧控制写入不能生效 | 证据来源核验；迟到事实不被覆盖 |
| R-06 Orthogonal States | Lifecycle、RunControl、OutcomeKnowledge、Completeness、ScientificEligibility、CurrentOutput 独立 | 无伪造成功、NoData ≠ NotExecuted |
| R-07 No Blind Replay | Armed/外部效果未知时先以原 OperationId 核对；不盲目扫描/删除/交付 | Host Journal/Spool、R0～R4 按实际动作验证 |
| R-08 Immutable Science | 真实 Acquisition、MethodSnapshot、CalculationExecution、Artifact、报告/签名/交付事实不可因外层失败抹除 | 数据提交与专业结算和 Current 提升分别验证 |
| R-09 Protected Promotion | 正式完整 Manifest、真实依赖版本、保护及 OutputSlot CAS 共同成立 | 动态依赖与 Output CAS 的 TOCTOU |
| R-10 Safe Quiescence | PauseRequested 与 Paused 不同；未知物理责任阻止无依据的静止确认 | 不能用 `ActiveWorkers == 0` 判断 Paused |
| R-11 Bounded Concurrency | 累计业务预算、活动并发、Compute/Memory、Worker Slot、Instrument Occupancy 分离 | 并发不超额；技术释放不释放专业占用 |
| R-12 Honest Recovery | Worker 崩溃、Lease 失效、队列丢失不能直接决定科学/物理结果 | 原业务身份、原操作和真实证据保持一致 |

**不可重新合并的身份：** WorkflowInstance / ExecutionScope / NodeExecution / Attempt / WorkIdentity / ClaimId / DispatchTicket / DelegationId / TaskId / AcquisitionRequestId / OperationId / DeviceCommandId / AcquisitionId / ArtifactId / CommitOperationId / OutputSlot / WaitId 分别标识不同事实。`MeasurementSession` 与 Task 是现有领域同一概念，不能再创建第二个平行 TaskExecution 聚合。

## 逻辑运行组件与分工

```mermaid
flowchart TB
  API["Web / Optional Desktop Shell / Server API"] --> APP["BC Application / Public Contracts"]
  subgraph BC["Domain Authorities: 8 BC + EXT-01"]
    WF["Workflow: Node/Scope/Control"]
    ME["Measurement: Task/Acquisition"]
    IN["Instruments: Runtime/Operation"]
    PR["ScientificProcessing: Calculation"]
    DA["ScientificData: Artifact/Protection"]
    RP["Reporting: Report/Delivery"]
    SM["Samples / Methods / Security"]
  end
  APP --> WF
  APP --> ME
  APP --> RP
  subgraph TECH["Shared Technical Runtime (logical, not independent services)"]
    DISC["Domain Pull Scheduler"] --> LED["Work Ledger: Claim/Lease/Fence"]
    LED --> DISP["Recoverable Dispatcher"] --> WK["Bounded Worker / Capability Lanes"]
    WA["Wake/Correlation"] --> DISC
    REC["RecoveryScanner"] --> DISC
    GOV["Technical Resource Governor"] --> WK
    MSG["Targeted Outbox/Inbox"] --> WA
    DEL["Delegation Coordination"] --> MSG
  end
  WF -. "discover/admit/execute" .-> DISC
  ME -. "discover/admit/execute" .-> DISC
  PR -. "discover/admit/execute" .-> DISC
  RP -. "recover/execute" .-> DISC
  WK -. "public domain handler" .-> WF
  WK -. "public domain handler" .-> ME
  WK -. "public domain handler" .-> PR
  WK -. "public domain handler" .-> RP
  WF -. "delegation" .-> ME
  WF -. "delegation" .-> PR
  WF -. "delegation" .-> RP
  ME -. "professional request" .-> IN
  ME -. "artifact" .-> DA
  PR -. "artifact" .-> DA
  RP -. "evidence" .-> DA
  IN --> ADP["Server DeviceHost Integration Adapter"]
  subgraph HOST["Trusted DeviceHost: independent process"]
    END["Authenticated Host Endpoint / Physical Fence"] --> J["Durable Command & Receipt Journal"]
    END --> SDK["Exclusive SDK Command Lane"]
    SDK --> SP["Reliable Acquisition Spool"]
  end
  ADP <-->|"versioned command / evidence protocol"| END
  SP -. "按序交接" .-> ADP
  ADP -. "核验并提交" .-> DA
```

**图约束：** 图中的虚线是公开领域契约或协调关系；不是最终 Assembly ProjectReference，不授权跨域 Repository 直接写入，不代表独立 DB、Broker 或微服务。Shared Runtime 的技术接口可独立实现；业务 Owner 不向其转让状态机/结算权。

| 技术组件 | 做什么 | 不能做什么 |
| --- | --- | --- |
| Domain Work Source | 从所属 BC 权威状态重建工作候选 | 从技术队列认定 Node 成功 |
| Work Ledger | WorkIndex、技术 Claim/Lease/Fence、可靠 Dispatch 关联 | 修改 Task/Acquisition 业务结果 |
| Domain Admission Gate | 原子检查当前 Owner Fence、控制路径、受理资格 | 信任过期 Ticket 的权限声明 |
| Worker Host | 有界推进、能力路由、受控取消、Checkpoint/Yield | 长期持有业务生命周期、决定物理成功 |
| Wake Coordinator | 技术 Correlation、WakeIndex、到期提示、重评估通知 | 判定等待条件成功 |
| RecoveryScanner | 扫描待结算责任、协调接管、派发 Observe/Reconcile | 将外部 Unknown 改为 NotExecuted |
| Resource Governor | 技术 CPU、Memory、Worker、I/O 容量、背压 | 接管 Instrument Occupancy 或业务准入预算 |
| Delegation Coordinator | 可靠请求/确认/查询/责任交接技术协议 | 创建中央 Child Job 领域状态机 |
| Message Facilities | 按需 Outbox/Inbox、重复与乱序处理 | 以消息代替业务状态源 |
| Trusted DeviceHost | SDK 唯一物理访问、实际命令/数据日志、接管 | 直接写 Server 聚合状态 |

## 状态与逻辑持久化目录

### 生命周期正交性

| 层次 | 独立概念 | 原则 |
| --- | --- | --- |
| Workflow 生命周期 | Created/Active/Completed/Failed/Cancelled | 终态不重开 |
| RunControl | Running/PauseRequested/Paused/StopRequested，StopCause | 不等于 Lifecycle；Paused 是安全静止结论 |
| ExecutionScope/NodeExecution | 实际 Scope、Node、Attempt、Activation | 不按 Worker/Dispatch 新建业务身份 |
| Wait | WaitId、Generation、Correlation、Deadline | 可跨 Worker 重启，响应先到仍可恢复 |
| Claim | WorkIdentity、ClaimId、Fence、Lease、DispatchTicket | 技术协调，不替代业务 Admission |
| Physical Operation | OperationId、DeviceCommandId、Armed、Receipt、OutcomeKnowledge | Unknown 不等于 Failed/NotExecuted |
| Scientific Content | Acquisition、Completeness、Integrity、ArtifactCommit | 发生、内容完整与科学资格独立 |
| Published Output | OutputManifest、DependencyFingerprint、CurrentOutput CAS | 科学结算成功不自动等于当前性 |

### 权威记录

| Owner | 逻辑记录 | 必须稳定/持久化的要点 |
| --- | --- | --- |
| Workflow | ExecutionPlan、WorkflowInstance、ControlEpoch、RootScopeId | 冻结发布版本及实际控制 |
| Workflow | ExecutionScope、NodeExecution/Attempt、Activation、ControlFlowDecision | 真实责任与选中路径；原子消费/交接 |
| Workflow | IterationSet、IterationItem、MemberKey、IterationSeal | 准入与 Seal 仲裁，全部已准入成员责任 |
| 各业务 Owner | DurableWaitReference、DelegationIntent、ControlBarrier | 稳定关联、代次、未决交接 |
| Measurement | Task、TaskWorkItem、AcquisitionRequest、Acquisition、MethodSnapshot | 实际专业活动、每次采集冻结依据、数据事实 |
| Instruments | InstrumentRuntime、ExecutionOccupancy、InstrumentOperation、AuthorityEpoch | 物理受理、冲突、安全和未结算效果 |
| ScientificProcessing | CalculationExecution、ProcessingConfigSnapshot、ResultManifest、Settlement | 输入、算法/ProcessorVersion、结果和专业结算 |
| ScientificData | ArtifactStaging、CommitOperationId、Artifact、Protection、DeletionClaim | 内容完整性、保留及安全回收 |
| Reporting | FormalReport、EvidenceManifest、DeliveryOperation | 固定报告输入、内容和真实交付效果 |
| Product Security | Auth、ES Signature、Audit Trail | 复用现有系统；真实内容及修订关联 |

### 技术记录

| 记录（逻辑） | 最小稳定键/字段 | 持久化/恢复要求 |
| --- | --- | --- |
| WorkIndex | WorkIdentity/OwnerRef/Generation | 可重建；不构成业务事实 |
| ClaimRecord | WorkIdentity/ClaimId/FenceGeneration/LeaseUntil | 必须支持原子竞争、不可复用 Fence、旧 Worker 拒绝 |
| FenceActivation | ClaimId/DomainEffectiveFence/状态 | Ledger ↔ Owner 可靠握手；ACK 丢失可核对 |
| DispatchRecord | TicketId/ClaimId/WorkIdentity/Mode | 至少可恢复地派发，不重复创建业务活动 |
| WakeIndex | WaitId/Correlation/NextCheckAt | 可重建；真实 Wait 归领域 Owner |
| Outbox/Inbox | Source+MessageId/ContractVersion/SourceFact | 必要投递可靠、消费幂等；Event 不是事实权威 |
| ResourceReservation | ReservationId/Owner/ResourceClass/Generation | 容量原子准入；真实资源释放凭证 |
| RecoveryScanCursor | Domain/Partition/Cursor | 可重建扫描优化，不决定责任是否已结算 |
| HostSession/ConnectionSession | 真实运行/连接代次、硬件身份 | 旧 Host 不自动保有新物理授权 |
| Host Command/Receipt Journal | OperationId/DeviceCommandId/参数/会话/Armed Window/Receipt | 命令去重、原副作用证据、乱序冲突保留 |
| Acquisition Spool | OperationId/Stream/SignalGroup/ChunkKey/内容校验 | 原始数据可靠落地、确认后清理唯一副本 |

**不得据此推断表数量、Aggregate Root 数量或实际接口命名。** WorkIndex、WakeIndex、ScanCursor 可重建；Fence 权威连续性、已建立的真实责任、实际 Receipt、Spool 和科学提交记录不可随意重置。

## 候选接口与版本契约

以下接口名和方法签名是设计提案。责任、受理和恢复约束已经确定。

### Domain ↔ Shared Runtime

| 契约（建议名称） | 最小功能 | 权威/约束 |
| --- | --- | --- |
| `IDomainWorkSource` | `Discover`, `Preflight` | 从所属 BC 权威状态发现候选；预检只读 |
| `IWorkLedger` | `ReserveClaim`, `Renew`, `Inspect`, `Reconcile` | Claim/Fence 技术权威，不能单独业务受理 |
| `IDomainAdmissionGate` | `ActivateFence`, `TryAdmit`, `VerifyProtectedCommit` | 本地受保护提交与控制、预算核验的线性化点 |
| `IExecutionDispatcher` | `DispatchRecoverably`, `InspectDispatch` | Ticket 可重复、可恢复 |
| `IWorkHandlerRegistry` | `ResolveExactContract` | 版本准确，缺失实现进入阻塞 |
| `IProfessionalWorkHandler` | `Advance(admittedContext)` | 调用专业 Node/Task/Pipeline 等 Executor |
| `IWaitWakeCoordinator` | `IndexWait`, `Correlate`, `Signal`, `ScanDue` | 真正的 Wait 成立与满足在领域 Owner |
| `IDomainRecoveryHandler` | `DiscoverOutstanding`, `Inspect`, `ReconcileOriginal` | 专业知识核对和结算归领域 |
| `IExecutionResourceGovernor` | `Reserve`, `Inspect`, `Release`, `Reconcile` | 技术资源；不释放物理 Occupancy |
| `IDelegationCoordinator` | `Inspect`, `DispatchOriginal`, `Reconcile` | 仅可靠交接，不产生中央 Child 状态机 |
| `IOutboxPublisher` / `IInboxConsumer` | 可靠投递与本地去重提交 | 只针对需要可靠投递的集成消息 |

### Published Language / 跨 BC 协议

| 协议 | 真实稳定身份与所需操作 | 标准失败处理 |
| --- | --- | --- |
| Delegation / CP-01 | DelegationId、ParentActivityRef、ChildRequestId、ChildActivityId、WaitId | 子侧 ACK 丢失按 DelegationId 查原 Child |
| Control / D08 | ControlCommandId、ControlEpoch、ParentPermit、BarrierId | 未决子受理需确认/撤销/安全核对，不能异步猜测 |
| Budget Grant / D09 | GrantId、Scope、Units、Consumer、Generation | 账实对账，不能按 ACK 丢失重复发放 |
| Physical Operation / CP-02 | OperationId、ActionContract、OccupancyId、AuthorityEpoch、CommandId | Armed 后根据原命令事实核对，不盲目重试 |
| Input / CP-03 | ResolvedInputManifest、MethodSnapshot/ProcessingSnapshot、Revision | 版本变化不得静默改变冻结输入 |
| Scientific Commit / CP-04 | CommitOperationId、StagingRef、ArtifactId、Integrity | ACK 丢失查原提交，不生成虚假新 Artifact |
| Output Promotion / CP-05 | DependencyFingerprint、OutputManifest、OutputSlotRevision | 受保护依赖版本与完整 Manifest CAS，冲突保留事实 |
| Reference Protection / CP-06 | ProtectionId、ReferenceOwner、DeletionClaim | 未决引用不能超时直接解除保护 |
| Reporting/Signature / CP-07/08 | EvidenceManifest、SignedBasis、DeliveryOperationId | 保留原签署/交付事实，不能自动附新版本 |

### Server ↔ DeviceHost 协议

| 子协议 | 必备身份 | 语义 |
| --- | --- | --- |
| Session/Capabilities | HostSession、ConnectionSession、HardwareIdentity、AdapterVersion | 双向可信身份、精确能力版本 |
| DispatchArmedCommand | OperationId、DeviceCommandId、AuthorityEpoch、OccupancyId、ActionVersion | Server Armed 先于命令；Host 记录可能调用窗口再 SDK 调用 |
| QueryOriginalOperation | 原 OperationId/DeviceCommandId | 重复派发返回原观察/Unknown，不重放 SDK |
| Receipt Journal | ReceiptKey、HostSession、Source、EvidenceScope | 可信追加、重复和冲突保留；旧发送者不能提交控制写入 |
| Data Transfer / Spool | ChunkKey、ContentDigest、DataContract | 原始数据可靠保存、乱序/缺失/冲突核验、明确 Durable ACK |
| Recovery/Stop | Host/Connection Generation、StopOperationId、TargetOperationId | 旧物理访问隔离；停止命令及真实安全独立核对 |

**版本协议：** NodeTypeVersion、DeviceActionContractVersion、ProcessorVersion、MethodRevision、ReportTemplateSnapshot 等均必须按实际已冻结契约解析；不允许恢复时静默使用 latest。

## 工作推进与恢复时序

### 一次 Work Turn

```mermaid
sequenceDiagram
 participant S as Domain Scheduler
 participant L as Work Ledger
 participant D as Domain Owner
 participant W as Worker
 participant R as RecoveryScanner
 S->>D: DiscoverCandidates / Preflight
 D-->>S: Candidate + immutable identity
 S->>L: Reserve Claim / Fence
 L->>D: Activate successor fence
 D->>D: Atomic owner gate / inspect original responsibility
 D-->>L: Admission mode + effective fence
 L-->>W: Recoverable ticket
 W->>D: Final protected admission
 D-->>W: Admitted context or blocked
 W->>D: Advance bounded professional turn
 D->>D: Persist checkpoint / wait / settlement
 W->>L: Reconcile or yield claim
 opt Crash or signal lost
  R->>D: Rediscover outstanding authority state
  R->>L: Reconcile original claim/dispatch
 end
```

**线性化边界：** Ledger Claim Reservation 与 Domain Owner Fence Activation 不同；跨资源必须可靠握手。Worker 执行结束不等于领域正式结算。长期 Wait 可靠提交后释放 Worker，原 Operation/Occupancy 继续存在。

### UV-Vis 实际采集至正式结果

```mermaid
sequenceDiagram
 participant W as Workflow / Measurement
 participant I as InstrumentRuntime
 participant H as Trusted DeviceHost
 participant D as ScientificData
 participant C as ScientificProcessing
 participant O as Output Owner
 W->>I: Request original InstrumentOperation
 I->>I: Intent + Admission + Occupancy + DispatchArmed
 I->>H: Authorized OperationId / DeviceCommandId
 H->>H: Durable journal + may-invoke evidence
 H->>H: 在数据库事务外调用 SDK，可靠暂存原始数据
 H-->>I: Actual receipt / original operation evidence
 H-->>D: 经 Server 接收端移交已暂存的数据块
 I->>I: Reconcile original operation (Unknown if insufficient)
 W->>D: Verify and commit original spectrum artifact
 D-->>W: Commit receipt / ArtifactId
 W->>W: Settle actual acquisition/request
 W->>C: Delegate fixed input/config calculation
 C->>D: Protect input / commit result artifact
 C->>C: CalculationSettlement
 C-->>O: Actual ResultManifest
 O->>O: Verify actual dependencies / full Manifest / protection CAS
```

**同一操作的五种独立结果：** Physical Occurrence、Acquisition Completeness、Artifact Integrity、ScientificEligibility、CurrentOutput Validity。不得以任何一项取代其他项。

### Pause / Cancel / Resume

| 阶段 | 受保护行为 | 不可推断 |
| --- | --- | --- |
| RequestPause | 根 ControlEpoch 提升、普通受理关闭、ControlBarrier 持久化 | 所有子进程和 SDK 已停止 |
| PauseRequested | 撤销/核对未决子受理许可；已受理动作安全完成/停止/核对 | 零 Worker = Paused |
| Paused | 真实安全静止条件及剩余责任保存经过确认 | 所有业务活动均已结算 |
| Resume | 新 ControlEpoch、重新发现原活动、重新 Claim/Admission | 旧 Ticket/Attempt 直接重用新权限 |
| StopRequested | 关闭普通执行；安全、证据和原责任结算继续 | 已完成采集、签名、交付从未发生 |

## Wait、Attempt 与可靠恢复

### Durable Wait 与人工/外部等待

`DurableWaitReference` 具有稳定 WaitId、等待类型、Scope/Attempt 关联、Correlation、Generation、Deadline 等信息。

等待类型可包括：

- Human response；
- Scientific Data / Input availability；
- External operation outcome；
- Resource availability；
- Retry due time；
- Device / instrument readiness；
- Recovery / reconciliation requirement。

约束：

- 等待状态必须持久化，不能仅依赖 Task、线程、内存 Promise 或客户端连接。
- 响应早于等待注册也必须能够通过持久化关联恢复。
- Worker 不长期占用等待中的执行槽位。
- 等待解除只代表重新评估资格，不自动意味着节点可以成功。
- 等待、暂停、租约过期、超时与取消不是同义状态。

### Retry、Attempt、Claim 和 Dispatch 必须分离

| 概念 | 含义 | 不代表什么 |
| --- | --- | --- |
| NodeExecution | 逻辑节点活动身份 | 不等于某次 Worker 调用 |
| Attempt | 该逻辑活动的一次专业执行尝试 | 不等于队列派发次数 |
| Activation | 由控制流形成的持久化激活事实 | 不等于可丢失 Signal |
| ExecutionClaim | 某 Worker / Scheduler 对责任的技术认领 | 不证明专业操作已开始 |
| Lease | 有限时间的认领/执行协调凭据 | 过期不证明原动作已停止 |
| FencingToken | 阻止旧持有者提交受保护状态的代次凭据 | 不自动阻止设备或外部系统执行迟到命令 |
| DispatchTicket | 一次技术派发关联 | 不等于新的科学尝试 |
| OperationId | 专业/外部副作用的稳定操作身份 | 不等于 Attempt 或 Dispatch |
| Receipt | 实际发生或执行结果的可信证据 | 不等于单纯 Worker 返回值 |

重试规则：

- RetryBudget 包含首尝试。
- 资源等待、进程崩溃恢复、Worker 接管不应自动消耗额外科学尝试预算。
- 技术重试默认使用原冻结输入、配置和业务操作身份。
- 新科学目的、参数或真实补测需要新的合法业务身份。
- 物理或外部操作结果 Unknown 时，不得因为超时、预算耗尽、设备 Idle 或 Lease 过期就当作未执行。
- 原操作必须先通过 Observe / Reconcile 核对，符合真实幂等能力时才可按原身份重试。

## 工作发现与公平性

1. **调度权威**：实际持久化状态决定可执行责任；ExecutionQueue/CandidateIndex 是可重建候选；Event/Signal 只触发重新检查；RecoveryScanner 找回失联、丢消息、到期和未结算责任。
2. **三层资格**：Scheduling Eligibility（值得检查）→ Claim Eligibility（允许协调认领）→ Professional Operation Admission（实际专业动作受理）。取得 Claim/DispatchTicket 绝不等于获得物理扫描许可。
3. **技术身份隔离**：`NodeExecutionId`、`AttemptId`、`ClaimId`、`WorkerId`、`DispatchId`、`OperationId` 不可互相替代；Worker 接管不默认生成新 Attempt 或新 Operation。
4. **Claim/Lease/Fence**：同一认领范围不得有冲突的有效认领；Claim 必须原子取得；接管提高不可回退的 Fence；旧 Worker 的受保护状态写入必须被拒绝，真实迟到回执仍可合法保全。
5. **暂停与取消的竞态**：Pause/Cancel 必须同时约束新的普通派发和新的专业受理；暂停前已正式受理的外部动作仍需完成、安全停止或核对。数据库 Fence 不能证明仪器物理动作已停止。
6. **外部副作用**：专业域负责稳定 `OperationId/OperationKey`、Intent、实际受理、Receipt 和 Unknown 核对；Lease/超时/Worker 崩溃不能证明未扫描。真实副作用不因数据库事务回滚而撤销。
7. **Worker 不是长生命周期状态机**：人工、资源或外部等待须持久化并释放不必要的 Worker 容量；各能力 Lane、设备物理占用和业务预算彼此独立；安全恢复不能被普通计算完全饿死。

认领记录与业务状态使用同一数据库、以 NodeExecution 为默认认领粒度、30 秒租约配 10 秒心跳、采用 .NET BackgroundService 与 Channel，均属于候选实现。不同专业活动通过各自的 Admission Fence 保护正式提交，租约参数需按最慢受保护操作与故障测试验证。
