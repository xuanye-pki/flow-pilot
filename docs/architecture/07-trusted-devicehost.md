# 仪器权威与 Trusted DeviceHost

首发在同一工作站管理同型号多台仪器，串行测量。Server 负责业务许可，独立 Host 独占 SDK，两个进程分别保留可核对的证据。

首发不自动接管可能存活的执行者，具体实现见[首发实施基线](00-first-release-baseline.md)。本篇保留物理权威、原操作及真实证据的约束；Software Claim/Lease/Fence 的通用结构后移，由单实例与本地事务门禁替代。Host 会话隔离、设备排他、迟到停止与可靠数据交接不随之省略。

## 层四 · 物理执行与回执窗口

时间由上到下。进入 Armed 后，即使应答丢失，恢复也必须查询原操作。

```mermaid
sequenceDiagram
    participant M as Measurement
    participant I as Instruments
    participant H as DeviceHost
    participant S as SDK
    M->>I: 申请原操作
    I->>I: 检查占用及代次，持久化 Armed
    I->>H: 原操作与稳定命令标识
    H->>H: 持久化可能调用窗口
    H->>S: 调用一次
    S-->>H: 带序号的点或数据块
    H->>H: 可靠暂存
    S-->>H: 关联原操作的结束或停止回调
    H-->>I: 回执及覆盖范围
    opt 应答缺失
      I->>H: 查询原命令和已存数据
      H-->>I: 已有证据或 Unknown
    end
```

## 物理身份、加载位置与占用

| 模型 | 角色 |
| -------------------------- | ----------------------------------------- |
| Instrument [AR] | 稳定设备身份、登记、物理硬件身份、配置/能力依据 |
| InstrumentRuntime [AR] | 当前连接代次、物理资源占用、AuthorityEpoch、安全门禁及未结算冲突责任 |
| ExecutionOccupancy | Runtime-owned 当前独占责任实体 |
| ConnectionSession | 当前及历史实际连接身份/代次，区别底层 DeviceConnection |
| DeviceHost / DeviceAdapter | 受控 SDK 执行与厂商适配基础设施 |
| Attachment | 有稳定身份的仪器所属附件，暂不独立 AR |
| LoadingContext | 实际装载关系及修订 |

InstrumentId、HardwareIdentity、Endpoint、ConnectionSessionId、HostSessionId 不同。PhysicalResourceKey 代表真实互斥资源；重复软件登记不产生两个物理许可，同地址不证明同硬件。配置修订不等设备实际动作。Capability 为可信版本化契约，实际能力结合当前硬件、附件、Adapter、实时条件；不新增能力聚合。连接 Connected 不代表设备 Idle/初始化/授权/实际测量资格；断开及重连不清除物理责任。观察记录含来源、session、时间及证据；旧观察可保留历史但不覆盖当前。高频遥测和历史不竞争根 Runtime CAS。

Readiness 按动作：L1 实际执行安全，L2 设备就绪，L3 科学适用性；每次物理测量重新核验。准备状态通过初始化/调零/基线/参比实际操作及适用条件建立，历史成功不是永久有效。设备准备、软件扣空白、样品角色分离。

五层权威：UserAuthorization、InstrumentOwnership（联机控制范围）、ResourceDelegation、ExecutionOccupancy、InstrumentLease；Lease 是技术接管，不是物理互斥或释放。Held/ReleaseRequested/RecoveryRequired 均在必要范围阻塞冲突占用；新业务占用使用新 OccupancyId。释放必须满足安全、无待消费许可及未结算冲突责任；RetainOnPause/ReleaseOnPause 均合法，默认未确认。资源仲裁默认建议 FIFO，优先级/aging 可受控，不危险抢占；安全停止/恢复不与普通动作排同一 FIFO。多资源优先复合互斥范围，否则原子全量预留或确定性顺序，不能靠虚假释放解除死锁。

**三层 fencing：** Software Claim/Fence（可变运行状态）、Instrument AuthorityEpoch（物理占用/受理权限）、Physical Access Fencing（SDK/通道真实访问）。前两层不能证明旧进程无法发送真实命令。所有 Workflow/Task/Manual/旧软件必须通过统一可验证执行边界，否则禁止并行冲突访问。DeviceHost 统一拥有 SDK 对象、连接、线程模型及冲突命令 lane。许可绑定原操作、资源、占用及冻结动作；首发新扫描许可的会话和业务版本核验见 [ADR-0002](../adr/0002-server-devicehost-ipc-journal-and-handoff.md)。首发采用独立 DeviceHost；具体适配器进程粒度按 SDK 的线程与隔离能力确定。Worker 接管不同于 Host 接管；后者需排除旧访问、核对当前物理安全及原责任，任何一个不满足不得开启新普通动作。RuntimeSafetyGate Normal/RecoveryRequired/Isolated 独立于设备 Idle；隔离仍允许必要事实/安全操作。

附件能力、配置、实际安装/运行分离；LoadingContext + LoadingRevision + AnalysisRowKey + SampleId + PhysicalPosition 固定实际依据；计划位置、人工装载确认、目标位置及设备回读分离。行拖拽不移动物理附件，安装或移动后按实际契约重核验。不虚构回读。Instrument 不更新物理 Sample 或行主体。

## 设备操作与恢复知识

InstrumentOperation [AR]，拥有稳定 OperationId、业务键 Owner + ActionSlot + Occurrence、不可变 Intent、Admission、OperationAttempt 内部实体、真实证据、唯一正式 Settlement。相同请求同语义返回原身份，不同语义冲突；实际重新扫描新操作身份，技术接管/重投递不新增物理动作。OperationAttempt 区别 AcquisitionAttempt、DeviceCommandId、Claim。设备业务动作和 SDK 命令不同，可一个动作包含多个底层步骤但要有明确命令身份/恢复边界。

DeviceActionContract 稳定动作类型/版本、参数、结果、Effect、ConflictProfile、Readiness、CompletionEvidence、StopCapability、ReplayPolicy、RecoveryCapability；DeviceActionRegistry 可信精确版本，历史实现不可静默替换。只读观察也必须满足 SDK 并发约束；同目标配置动作不当然幂等。未知 SDK 错误不转换成 NotExecuted。

普通采集/写操作的执行协议（本机安全 Stop 的窄范围例外见下文及 ADR-0002）：

```text
EstablishIntent（稳定身份、冻结动作）
  → CommitAdmission（父控制、实际占用、epoch、冲突责任原子建立）
  → DispatchArmed（持久化不可判定窗口、真实命令/尝试身份）
  → Host Command Journal（持久化原命令、参数及可能调用窗口）
  → SDK invocation（事务外，唯一受控 DeviceHost）
  → Receipt Journal（可靠实际证据）
  → Reconciliation / Knowledge Assessment
  → OperationSettlement + 原责任注销或可靠交接
  → 必要 OccupancyRelease（独立资格）
```

Admission 不代表真实送达；Armed 后、回执可靠保存前发生故障，可能命令未发或已执行，不可仅依数据库判定。相同派发消息不能重复调用 SDK；旧许可不能跨 epoch 普通执行；已经进入副作用窗口保留原责任至核对。Admit vs Pause、Arm vs Takeover、Admit vs Release 以及迟到 Stop 必须可靠协调。每个阶段短事务，设备 SDK 在事务外执行，Outbox 仅可靠投递/唤醒。

首发在 Admission 与 Arm 处共同锁定父/Task 控制和相关资源记录，Arm 再核验当前许可。Host 普通采集/写命令的调用前日志失败则禁止 SDK 调用；不能只记录 Server Armed 或等待原谱生成后才登记命令。同一命令同参数重查原结果，不同参数报冲突；Host 崩溃或查无记录不能单独证明原命令未执行。安全 Stop 先尽力记录，日志完全失败时仅允许经现有 Host 通道停止已知当前原操作，保留证据不完整事实，不扩展普通动作、伪造可靠结算或解除 Unknown。介质及例外细则见 [ADR-0002](../adr/0002-server-devicehost-ipc-journal-and-handoff.md)，调用前耐久性、重启去重及实际文件写入顺序必须经 S0 验证。

Lifecycle Prepared / Admitted / Active / Settled；Unknown 属于知识不足及 RecoveryRequired，不是成功/失败终态。DeliveryKnowledge（Unknown/NotDelivered/Delivered）+ AcceptanceKnowledge（Unknown/NotAccepted/Accepted）+ OutcomeKnowledge（Unknown/NotExecuted/InProgress/Completed/Failed/Interrupted）+ SafetyKnowledge（Unknown/Unsafe/SafeForScope）各自有证据范围。当前安全不证明原结果。真实证据冲突保留两者、不 last-write-wins。

ExecutionReceipt Journal 追加不可变记录，稳定回执键、来源及适用证明范围，乱序/重复/冲突核对。旧 Worker/Host 的真实回执可合法保存，但过期执行者不能提交当前协调状态或输出。迟到证据不重开原结算，必要时记录异常及隔离。

StopOperation 复用 InstrumentOperation，独立 OperationId + 目标原操作。取消请求、停止受理、停止命令完成、原动作停止、资源可释放不同。DrainOnly/CooperativeStop/OutOfBandStop/HardwareInterlock 按 SDK 及设备验证；不能为强制停止而任意并发 SDK。全局 Stop() 的迟到风险必须在资源交接前排除，否则会误停下一任务。扫描自然完成时保留 Completed 事实，即使上游 Cancelled。若已记入日志的 Stop 在下发前观察到原扫描自然完成，则将这次 Stop 单独结清为 NotExecuted；不能据此改写其他可能已下发的 Stop。Stop 开始调用前日志受理后，其执行与证据结算不随控制流或 CLI 请求取消而撤销，由 Host 的本地有界预算约束；服务退出仍服从剩余退出预算。预算耗尽时隔离仪器连接，尚未下发的 Stop 结清为 NotExecuted，已进入调用窗口但结果未确认的 Stop 保留 Unknown。

ReplayPolicy：NeverAutomaticallyReplay / ReplayWhenNonExecutionProven / ReplayWithVerifiedDeviceIdempotency；原命令重放资格需真实未执行且排除迟到执行，或实际设备原生幂等契约。设备重启、命令键保留期限及参数冲突均需验证。软件请求唯一、消息幂等、结算唯一不等于物理 Exactly-once：Armed 无回执状态无法区分零次与已执行，对无查询/幂等设备安全优先，保留阻塞。不得强行重放。

R0～R4（非递进等级，按设备/动作）：R0 无可靠自动核对；R1 查询当前真实状态（不能推断历史未发生）；R2 原命令回执关联；R3 原数据回取；R4 已验证设备幂等及查询。Observe/Reconcile 不隐式执行新扫描。原操作的 `Unknown` 按历史证据保留，新独立扫描的受理按 [ADR-0005](../adr/0005-s1-module-boundaries-persistence-and-sp-storage.md) 恢复。通用 ForceRelease/ForcedSettlement 不在首发范围。人工核对只在实际证据范围合法，不能补造 SDK 回执。

OperationSettlement: Completed/Failed/Interrupted/NotExecuted（不是用户取消语义），实际结果、证据、保护及必要安全责任处置成立后提交。原操作结算、Runtime 原责任注销、需要保留的数据回取或安全停止责任须原子交接/等价机制。整个仪器业务占用另行释放，不随单次操作结算自动销毁。设备准备动作复用同一协议，PreparationBasis 有明确配置/附件/适用证据；基线若形成真实科学数据由 Measurement 确认 Acquisition，Data 保存 Artifact；不为内部调零虚构光谱。

## 服务端与 Host 之间的协议草案

**Server 是 gRPC 服务端，DeviceHost 是 gRPC 客户端，主动连接 Server。** Host 建立控制与原谱交接两个双向流：Server 通过控制流下发命令、停止及原操作查询，Host 返回关联观察和回执；Server 经原谱流请求指定范围的块，Host 返回数据，Server 完成耐久接收后发送精确范围 ACK。原六个短 RPC 的业务语义保留为流内消息，事件通知只作唤醒，不再单设 `WatchEvents`。Server 配置 UDS/TCP 监听，Host 配置相应连接目标，重启后生效，共用 `.proto` 契约与服务实现。具体选择与边界见 [ADR-0002](../adr/0002-server-devicehost-ipc-journal-and-handoff.md)；重连不恢复旧许可或自动续扫，断流与 gRPC 超时/取消不能作为物理停止证明。

首发仅接入一个管理员预登记的受管 Host；`DeviceHostId`、进程会话和真实仪器身份分别核验。TCP 使用 mTLS 并将证书身份映射到 Host 登记，UDS 使用受控服务账号及 socket ACL；维护换证后关闭旧连接并重新鉴别。控制与原谱流使用独立 Channel、连接池和底层连接，显式绑定同一 Host、HostSession 与接入代次；重复有效控制连接不得自动替换旧连接。各流收发及内存队列有界。

Server–Host 失联而仪器连接及耐久存储正常时，Host 继续读回并保存当前有限波长扫描，禁止下一次扫描和自动换样。扫描前按预计新增写入预留容量，运行中按时间间隔检查；空间不足或写入失败时尝试受控停止并保全可靠部分谱。仅原谱连接失效也关闭新扫描。积压获得 Durable ACK 且原责任和安全对账完成后，无待人工处置事项即可免重启恢复。仍待人工处置的事项须取得操作员确认。Server 对账入口和门禁仲裁见 [ADR-0003](../adr/0003-single-instance-exclusivity-and-runtime-platform.md)。仪器 TCP 断开、仅采点超时及历史 `Unknown` 后恢复独立扫描的规则见 [ADR-0005](../adr/0005-s1-module-boundaries-persistence-and-sp-storage.md)。

最小本机查询/停止 CLI 不增加产品登录、角色鉴权或专用运维账号/组白名单，沿用本机 IPC 端点访问边界，请求已经运行的 Host；沿用同一 SDK 连接及停止仲裁，绑定当前原操作，不自行控制仪器或打开 Host SQLite，不授予新采集、解除 Unknown 或业务结算能力。本机 Stop 不依赖 Server 在线授权普通采集，Host 关联原目标与来源并进入测量恢复门禁；可取得的 OS 来源信息作为技术证据，不冒充产品用户审计或签名，Server 恢复后按原责任核对。

Host 正常服务退出先关闭新受理，对当前原操作有界受控停止并保全可靠部分谱及未 ACK 副本，再关闭仪器连接；自然完成仍保留 Completed。退出等待超时或被强制结束不能作为安全完成证据，重启须恢复原责任，不自动续扫；维护升级先进入既定维护窗口。日志完全失败仅适用已批准的安全 Stop 例外，具体超时及目标平台服务行为须验证。

| 子协议 | 必备身份 | 语义 |
| --- | --- | --- |
| Session/Capabilities | HostSession、ConnectionSession、HardwareIdentity、AdapterVersion | 双向可信身份、精确能力版本 |
| DispatchArmedCommand | OperationId、DeviceCommandId、AuthorityEpoch、OccupancyId、ActionVersion | Server Armed 先于命令；Host 记录可能调用窗口再 SDK 调用 |
| QueryOriginalOperation | 原 OperationId/DeviceCommandId | 重复派发返回原观察/Unknown，不重放 SDK |
| Receipt Journal | ReceiptKey、HostSession、Source、EvidenceScope | 可信追加、重复和冲突保留；旧发送者不能提交控制写入 |
| Data Transfer / Spool | ChunkKey、ContentDigest、DataContract | 原始数据可靠保存、乱序/缺失/冲突核验、明确 Durable ACK |
| Recovery/Stop | Host/Connection Generation、StopOperationId、TargetOperationId | 旧物理访问隔离；停止命令及真实安全独立核对 |

**持久化 ACK：** Server 仅在所确认范围的内容可靠写入、覆盖/摘要核验、可重查的存储关联及接收回执提交后确认。ACK 固定原操作、流/组和块范围，不以“收到数据”或结束回调替代可靠接收；部分范围 ACK 不代表整次采集完整。Host 只清理已确认副本；ACK 丢失重传原数据，Server 返回原接收结果。磁盘满、日志失败或持久化结果未知时不发成功 ACK，保留原数据及责任。

**版本协议：** NodeTypeVersion、DeviceActionContractVersion、ProcessorVersion、MethodRevision、ReportTemplateSnapshot 等均必须按实际已冻结契约解析；不允许恢复时静默使用 latest。

---

## 执行权与恢复必须分别成立的三条保证

1. **L1 Software:** 首发机器范围单实例 + 事务控制/版本门禁，防止过期控制写入；通用 Work Ledger Claim + Domain Admission Fence 在引入自动接管等能力时重新评估。
2. **L2 Instrument:** InstrumentRuntime AuthorityEpoch + Occupancy + InstrumentOperation Admission，防止冲突业务物理受理。
3. **L3 Physical:** DeviceHost/SDK 真实访问排他及旧 Host 隔离，防止旧命令继续影响设备。

L1/L2 的数值正确 **不证明 L3 已成立**。R0～R4 是按设备/动作的能力分类而不是线性等级。历史 `Unknown` 的独立扫描恢复按 ADR-0005 核对安全、交接并一次确认。此规则只恢复新独立扫描受理，原操作结果、科学数据和工作流结算按证据保留。通用 `ForceRelease` 和 `ForcedSettlement` 不在首发范围内。

回执与数据是两条独立通道。收到停止回调可确认目标动作结果，不能据此重建漏收光谱。操作员重启后确认继续也不能授权重放结果未知的扫描。
