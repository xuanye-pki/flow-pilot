# 科学数据提交、保护与生命周期

首发以 PostgreSQL 记录逻辑身份、提交及存储关联，受管文件保存原始光谱。下面的协议约束数据库和文件操作的可见顺序，以及失败后仍须保留的责任。

首发采用[实施基线](00-first-release-baseline.md)的正式内容仅追加策略：原谱、可靠部分谱、正式计算结果、报告及必要证据不提供删除/回收/归档入口。保留可靠提交、必要内容与来源关联、完整性检测及备份恢复；下文 DeletionClaim、危险处置、自动 GC 和 Archive 的执行协议为扩展参考，FT-19 随开放删除重新验收。

唯一主要聚合根 Artifact。数据独立于生产者生命周期；各专业领域负责真实产生事实，BC-07 负责实际科学内容及其正式提交、保护、可用性、完整性与生命周期。数据存储、科学身份、当前输出及引用职责不能合并为全局结果表。

```mermaid
classDiagram
    class Artifact {
        <<AggregateRoot>>
        ArtifactId
        ImmutableDescriptor
        Integrity
        Lifecycle
        Version
    }
    class ArtifactDescriptor {
        <<Immutable>>
        TypeAndSchema
        PayloadDescriptor
        Origin
        DerivationBasis
    }
    class ArtifactProtection {
        <<DurableRecord>>
        ProtectionId
        Owner
        Purpose
        State
    }
    class ArtifactReference {
        <<ValueObject>>
        Binding
        RetentionMode
    }
    class DeletionClaim {
        <<OperationRecord>>
        OperationId
        TargetGeneration
        Phase
    }
    class StorageObject {
        <<Infrastructure>>
        ObjectId
        Generation
        Location
        ContentDigest
    }
    Artifact *-- ArtifactDescriptor
    ArtifactProtection --> Artifact
    ArtifactReference ..> Artifact
    Artifact ..> StorageObject
    DeletionClaim ..> Artifact
    DeletionClaim ..> StorageObject
```

## 独立科学身份与可靠内容提交

| 概念 | 含义 |
| --------------------- | -------------------------------------------------------------- |
| ArtifactId | 稳定、独立的科学数据对象身份 |
| ArtifactDescriptor | 不可变 Type、Schema、PayloadDescriptor、Origin、DerivationBasis 和创建依据 |
| PayloadDigest | 内容校验及等价依据，不是科学身份 |
| StorageObjectId | 实际物理存储对象身份、位置及代次 |
| CommitOperationId | 某次可靠科学内容提交的稳定操作标识 |
| ArtifactStaging | 候选内容接收、完整性验证及可靠提交责任 |
| ArtifactCommitReceipt | 实际正式内容提交的可信结算依据 |
| IntegrityEvidence | 实际校验目标、版本、内容、时间及结论 |

- 允许多个独立科学产生事实具有相同内容摘要；不能因摘要一致合并科学数据身份。相同提交请求重复返回原 ArtifactId；相同操作键不同实际描述或内容，识别冲突。候选预分配身份不表示已完成正式提交。
- ArtifactDescriptor 的科学解释不可变，不允许通过升级 Schema、修改单位标签或替换 Origin 静默改变历史含义。Type、DataSchemaVersion、Codec、实际算法版本、并发版本分别表达不同事实。保存来源区分真实生产者、采集/计算/报告实际关联、导入声明与可信验证，不补造缺失历史。
- Spectrum、CalibrationCurve、StructuredScientificResult、Report 文件等拥有明确类型化数据契约。大型密集数组、Blob 及历史所有引用不纳入 AR 完整加载范围；定义真实坐标与 SignalGroup、A/T/E 含义、单位、缺失/覆盖及数据解释。部分原始数据可依法正式提交，但其科学完整性及消费资格由真实契约决定，不因存储成功自动成为完整采集。
- 同一 Artifact 的物理表示、存储位置及可用性可以合法变化；原逻辑内容必须保持确定、可验证。恢复完全相同内容可以保持身份；新的修正、重算、后来取得的不同科学内容建立新的科学数据身份。

```mermaid
stateDiagram-v2
    [*] --> Receiving
    Receiving --> Sealed
    Sealed --> Verified
    Verified --> Committed
    Receiving --> Abandoned: 合法关闭候选责任
    Sealed --> Abandoned: 合法关闭候选责任
    Verified --> Abandoned: 可靠确认无正式提交
```

Staging 的封闭不意味着真实采集范围完整；Committed 表示可靠内容及实际正式身份成立；Abandoned 只在原提交资格可靠关闭并排除迟到提交后成立，未知提交不等于可清理。真实接收数据应可靠保存，不因 UI 丢帧或候选未结算而丢弃。

**首发清理门禁：** 仅清理 Host 已收到准确范围持久化 ACK 的数据副本、纯预览，以及提交资格已关闭且不承担原始数据/恢复责任的失败临时文件。关闭资格与正式提交使用同一候选记录事务仲裁；关闭后迟到提交拒绝，提交已成立或未知时不得按“暂时无引用”或 TTL 清理。可靠原始数据不能因生产者失败就被归类为临时文件。

**耐久性与容量失败：** 摘要校验不替代可靠写入；文件系统写入/发布、元数据提交和 ACK 顺序必须在实际部署环境验证。磁盘满、写入失败或持久化状态未知不返回提交成功、不发成功 ACK；关闭新普通采集，保留必要停止/核对能力。内容损坏/缺失追加完整性证据，阻止不合法消费，不能改写历史事实。备份与替换机还原按[发布篇](04-verification-and-release.md)及实施基线验收。

正式提交要求实际内容可靠写入且校验成立、稳定操作键、真实生产者受理及合法内容关联、必要保护、可靠回执与操作结算。内容先可靠，正式引用随后成立；真实物理发生记录不需要等所有数据完整才承认。ArtifactCommit 不等于 Acquisition/Calculation/Report 的专业结算，更不等于 Current Output 提升。

物理去重是可选优化：只在实际验证的等价内容、合法安全边界与可靠关联成立时共享 Payload，不共享科学身份、不绕过保护或实际授权。P0 保持身份与物理内容分离，自动去重可后置。数据完整性、实际可用性、Schema 兼容、科学消费资格、当前性分别表达；存储不可达不直接说明损坏。

**逻辑事务 SD-TX-01～10：** EstablishStaging、RecordReceivedData、SealPayload、VerifyPayload、EnsureDurablePayload、CommitArtifact、ConfirmProducerAssociation、ReconcileCommit、AbandonStaging、RecordIntegrityEvidence。稳定原始提交责任用于恢复：内容已写入但回执丢失时核对原操作，不盲目创建新的科学身份或重新运行科学活动。

## 引用、保护及必要证据闭包

| 维度 | 候选取值 | 权威 |
| ------------- | ------------------------------------------------ | --------------- |
| Binding | Fixed(ArtifactId) / Dynamic(OutputSlotReference) | 实际引用者与源范围 |
| RetentionMode | Historical / Retaining | 实际引用契约 |
| Formality | 正式/临时，按实际受理及提交 | 活动所有者 |
| ScopeValidity | Current / Stale | 输出范围所有者 |
| Protection | 实际有效保护记录 | Scientific Data |

这些维度正交。Fixed 不意味着一定 Retaining；Dynamic 不意味着必然是当前有效的科学输入。动态引用进入正式科学计算、报告或签署之前要解析为实际固定 Artifact 及必要来源修订。Historical 不单独承诺长期保留内容；正式读取或执行仍须建立实际活动保护。Dynamic + Retaining 保留实际已采用内容及相应交接责任，不承诺所有历史指向永远保存；源逻辑槽持续存在的承诺须由真实来源生命周期契约明确。

ArtifactReference 是引用者所属值对象或业务记录，可按稳定 ReferenceOwner、PurposeKey、发生身份标识。ArtifactProtection 由 BC-07 管理，以实际 ArtifactId、保护身份、业务责任 Owner、Purpose、稳定操作键和状态记录。不将所有保护集合加载进入 Artifact 根，不设中央可写引用图，不以计数作为唯一删除依据。

| Protection Purpose | 典型责任 |
| ------------------ | ---------------- |
| RetainingReference | 实际保留型引用（含当前输出） |
| ActiveExecution | 执行中已冻结正式输入 |
| PendingCommit | 可靠提交及未知结算 |
| FormalEvidence | 必要报告、审核、分支、签名等证据 |
| ActiveRead | 当前必要读取及存储位置保护 |
| Recovery | 尚未结束的真实恢复责任 |

保护阶段：Reserved（已有效）→ Attached（关联已核实）→ Released（终态）；同一操作重复返回原结算，不能复活已经解除的发生身份。新保护责任需新的合法发生依据。历史 ProtectionReceipt 不自动证明当前仍有效；正式引用提交必须再次符合实际资格。多个业务所有者可独立保护同一 Artifact，某一所有者无权解除他人责任。

**保护先行：** 同一资源中正式引用及保护可原子成立。跨资源时，先可靠建立 Reserved 并阻止冲突删除，再提交引用，最后恢复关联确认。关联结果未知保持保护；释放前必须取得真实责任终止依据，并在原业务提交权威处关闭迟到引用提交资格。TTL、Worker lease、暂时查不到 Owner、过期缓存均不是解除保护依据。输出替换保护新内容后再合法解除旧当前责任，CAS 失败保留原合法当前引用；长期人工等待、暂停及接管不能释放活动责任。

**证据清单：** EvidenceManifest 是实际 Evidence Owner 管理的不可变必要证据集合（成员、实际版本、契约）。科学派生关系不等于保留关系，也不等于必要证据闭包。必须覆盖实际正式契约所需的内容和非 Artifact 业务事实；不默认保护全部历史科学数据。非 Artifact 证据由实际业务所有者冻结并保证必要历史保留。正式发布前需完整闭包及保护成立；Hash、签名和保存文件名不能替代实际证据可读性，历史可追溯、内容可读、证据保留与完整复现分别判断。实际签署成功后的业务提交冲突不得破坏原必要签署证据。

**生命周期门禁：** 新保护与冲突逻辑删除认领共享实际一致性门禁；新物理内容关联/读取与物理删除认领同样需要真实协调。有效保护存在不得认领冲突删除；删除认领有效时不得建立冲突保护。逻辑 Artifact 与共享物理对象的删除资格独立核验。缓存引用计数可用于候选发现与查询优化，不授予不可逆操作。未知提交、迟到执行或删除结算不能确定时，保持相应门禁。

**逻辑事务 PR-TX-01～11：** ResolveReference、EstablishProtection、CommitRetainingReference、ConfirmProtectionAssociation、ReplaceRetainingReference、CloseReferenceAdmission、ReleaseProtection、FreezeEvidenceManifest、CommitEvidenceResponsibility、ClaimDeletion、ReconcileProtection。统一已有 CP-06/07，不新建通用数据保护聚合。

## 生命周期、RetentionPolicy、归档和安全回收

| 维度 | 语义 |
| ------------ | -------------------------------------------------------------- |
| Lifecycle | Retained / Reclaiming / Reclaimed；科学身份的合法保留责任 |
| Availability | Online / Archived / Unavailable / Lost / NotRetained，按真实存储依据表达 |
| Integrity | Verified / Unverified / Corrupted，注意校验对象和范围 |
| Protection | 实际保护责任，不等于生命周期状态 |

归档改变存储位置与访问层级，保持 Retained；损坏、意外丢失或存储暂时不可达不变成合法回收。Reclaimed 是逻辑回收终态，保留必要历史身份和处置事实，不用尚存在的共享字节或旧备份自动恢复消费资格。

**RetentionPolicy** 采用轻量版本化策略及实际处置求值，不建立独立 AR。规则依据真实 Origin/ScientificRole、有效保护、强制保留义务、待结算责任、生命周期和授权。多个保留条件合取；局部策略、期限到期及普通权限不得覆盖已成立责任。Eligible 只生成处置候选，认领及不可逆授权时仍需权威复核实际条件。保留实际策略版本、授权、理由和处置证据。

| 内容类别 | 默认规则 |
| ------------------------ | -------------------------- |
| 原始实际采集及可靠部分原始数据 | 禁止普通自动 GC；可以可靠归档 |
| 原始数据显式处置 | MVP 禁用；需要独立产品合法处置契约及全部义务解除 |
| 当前成功输出 | 在合法替换前保护；失败的新结果不解除旧输出 |
| 正式证据 | 保留实际必要闭包，撤销报告不自动解除 |
| 活动执行、未结算提交、读取与恢复 | 维持必要责任 |
| 无其他保护的历史普通技术结果 | 满足策略及实际资格后允许回收 |
| 临时 Preview 或已合法关闭提交资格的暂存 | 按独立临时寿命与清理协议处理 |
| 导入数据 | 依据实际来源及是否承担原始分析依据等角色判断 |

**Archive / Restore 协议：** 可靠写入目标、验证完整逻辑内容及恢复路径、提交正式存储关联，再依据真实副本门禁清理旧位置。目标写入或验证失败、关联结算未知，原唯一可靠副本不删除。已建立保护不必意味着永远在线，但归档不能破坏实际执行和证据读取契约。需要恢复时固定原实际 Artifact，核验可靠内容与原 Schema/逻辑描述一致后提交新存储关联，保持科学身份；不将近似重算、重新扫描或重新渲染冒充原内容恢复。活动读取应持有实际内容/位置保护。正式归档和备份是独立能力，备份只有具备可靠定位及恢复依据才能参与原内容恢复。

**AuthorizedDisposal：** 区别解除引用、逻辑回收、物理副本清理及明确范围完整物理擦除。处置权限不替代保留及实际生命周期资格，签名按现有真实安全规则；不硬编码未确认的法规期限。物理受控删除不能宣称包含其他版本、离线备份或全部介质的擦除。

**DeletionClaim：** 持久化稳定操作身份、准确逻辑/物理目标、目标 generation、策略依据及阶段。候选 Claimed → Armed → Settled 或 InDoubt；尚未授权不可逆执行时可合法撤销为 Aborted。Armed 代表外部删除可能发生，不代表删除完成。原目标存在不足以证明旧删除不会迟到；撤销及恢复目标使用前要确认原目标可靠、旧执行安全终止及实际内容仍成立。物理删除操作在短事务之外，固定实际对象/版本，重试原操作不以当前内容摘要解析新目标。版本条件删除或不复用实际存储位置等机制须根据真实存储验证；本地 fencing 不天然隔离外部删除。

```mermaid
flowchart TD
    A[Evaluate policy and blocking responsibilities] --> B[Claim logical reclamation]
    B --> C[Settle logical reclamation and historical record]
    C --> D[Evaluate physical object associations and pins]
    D --> E{No required association or pending responsibility?}
    E -->|No| F[Keep shared object]
    E -->|Yes| G[Claim and arm exact physical deletion]
    G --> H[External delete]
    H --> I{Authoritative outcome known?}
    I -->|Yes| J[Settle actual outcome]
    I -->|No| K[Keep claim and reconcile]
```

一个 Artifact 合法 Reclaimed 后其他共享 Artifact 可以继续保留相同物理内容；已经终止的身份不能借共享内容访问或自动复活。逻辑回收需原子结束内容关联并持久化后续必要物理清理责任，物理对象删除须核验所有必要关联、待提交、读取及恢复责任。新去重关联与物理删除认领原子协调；危险对象不复用，可在独立且安全的新对象建立确实相同内容。删除未知时保持门禁，按原目标与权威证据核对；部分物理副本清除如实记录，不盲目推断完整删除或原因。

**完整性事故与历史：** 单副本损坏/丢失不等于整体 Artifact 丢失；访问超时、Codec 不兼容、损坏、确认丢失、合法回收分别表达。追加真实 IntegrityEvidence，隔离损坏副本，以验证相同逻辑内容恢复具备资格的原 Artifact。不改写历史计算/采集/签署事实。Tombstone 使用原 Artifact 的终态历史表达（稳定 ID、类型/Schema、来源、必要派生、原提交及合法处置依据等），不是新聚合。必要历史信息根据追溯和实际处置要求保留，不自动承诺所有元数据永久存在。数据库与 Payload 恢复点需要核对历史保护、处置及未结算删除，不能通过旧备份自动恢复危险消费资格。

**逻辑事务 LC-TX-01～12：** EvaluateRetention、ClaimLogicalReclamation、SettleLogicalReclamation、ClaimPhysicalDeletion、ArmDeletion、SettlePhysicalDeletion、AbortDeletion、ReconcileDeletion、BeginArchive、CommitArchiveLocation、RestorePayload、SettleIntegrityRecovery。逻辑/物理删除认领复用 PR-TX-10；不形成第二套删除权威。

**MVP：** 可靠提交、不可变内容、正交引用、持久化必要保护、原始数据保护及历史身份 P0；自动 GC、自动去重、归档可后置。安全物理回收启用前必须证明实际门禁、删除执行隔离及未知结果恢复，不满足则保持禁用。完整性的科学复现承诺需要实际输入、历史算法及环境、参数、单位、随机状态和必要保留契约，不能由 Traceability 或 Hash 单独推断。
