# 报告、交付与产品安全

手动入口与工作流节点共用报告能力。首发交付文件和软件内打印；外部系统目标保留下述扩展契约。

仅两个主要 AR：FormalReport 和 DeliveryOperation。报告文件内容仍由 BC-07 Artifact 管理；现有 ReportTemplate、ES/权限/Audit Trail 按实际能力复用。不重新建设模板治理、科学计算、电子签名、审批或企业集成平台。

## 正式报告与实际输入冻结

```text
FormalReport [AR]
├── FormalReportId / ReportSource / Stable RequestId
├── ReportTemplateSnapshot
├── ReportInputSnapshot
├── GenerationState
├── GenerationSettlement
│   ├── ReportFileManifest
│   └── EvidenceManifestReference
├── PreviousReportReference?
├── Review / Publication / Withdrawal references
└── ConcurrencyVersion
```

FormalReport 表达独立正式生成及业务事实；ReportFileManifest 引用实际不可变 Artifact，而不是可覆盖的文件路径。报告来源可为 Workflow、ExecutionScope、Task、ReprocessingSession 或合法明确的多来源选择；不强制造虚假的上游 Task 或 Acquisition。正式报告生成与 Scope Owner 当前报告提升、审核、签名、发布、交付分别结算。

| 模型 | 职责 |
| ----------------------- | ---------------------------- |
| ReportGenerationRequest | 稳定应用请求、来源、模板、输入选择、输出契约及显示选项 |
| ReportTemplateSnapshot | 实际模板、必要资源及解释版本；无可靠源版本时冻结实际内容 |
| ReportInputSnapshot | 实际来源、表和字段修订、固定科学输入、渲染配置及上下文 |
| ReportGenerationAttempt | 原报告的技术渲染尝试、实际版本和诊断 |
| ReportFileManifest | 必要/可选文件实际内容身份与类型 |
| EvidenceManifest | 证明正式事实所需的必要证据闭包（非渲染输入同义词） |
| PreviousReportReference | 新报告修订的合法前序关系 |

稳定请求相同语义返回原受理及结算，语义变化冲突或新业务请求。实际生成依据冻结后才建立正式受理（MVP 建议 FormalReport 从 Generating 开始，尚未受理请求由请求记录表达）。技术重试不变更冻结模板、输入、渲染器契约或报告身份。用户主动重新生成或修改内容建立新报告；相同文件字节不合并独立业务事实。

**模板复用：** 既有 ReportTemplate 生命周期保留，ReportTemplateAdapter 承接布局及字段绑定。校验旧渲染器能否只读取实际冻结输入；模板依赖的子模板、资源、样式、字体及其他会影响内容的依据，按实际渲染契约冻结。仅 TemplateId 或 Hash 不足以保证历史内容。模板修订、实际输入、渲染器版本、报告身份及并发版本不同。旧模板能执行公式并不表示它可继续执行正式科学计算与 QC。

**输入冻结：** 按 CP-03 解析合法当前或明确定义的历史输入；固定 SampleId、表修订、RowId/FieldId、行集、组、实际方法/采集、科学结果、统计观察集合、EvaluationRecord、Spectrum/SignalGroup，以及实际显示参数。不同来源可具有不同科学方法或采集版本，但必须满足明确兼容契约；同一完整科学结果的必要字段不能从多个不同 Manifest 混拼。表快照只读，不新增 ReportSampleTable 或重新管理 GlobalResultTable。正式消费前应取得实际输入保护、权威修订核验及合法受理；跨资源简单循环读取版本不足以证明一致。固定历史输入不要求仍为 Current；Stale 动态结果不得无提示作为当前有效科学分析。

**展示边界：** Reporting 绑定 BC-06 真实浓度、统计及 QC。报告可配置行排序/可见选择、列标题、显示精度、明确等价单位转换、图例和图形视图；显示集合不改变实际统计观察集合。若模板只展示若干样品行但统计覆盖更大集合，在实际契约中明确范围。科学重统计、峰值、插值、积分、平滑、空白扣除等回 BC-06 正式生成新结果。光谱图绑定实际固定 Spectrum、组、坐标和单位；渲染抽稀或裁剪不是新的科学数据，不能伪装为完整实测。

```mermaid
flowchart TD
    A[Stable generation request] --> B[Freeze actual template and input]
    B --> C[Protect required inputs and admit report]
    C --> D[Render from frozen input]
    D --> E[Commit actual report file artifacts]
    E --> F[Freeze and protect complete evidence]
    F --> G[Settle FormalReport]
    G --> H[Scope owner verifies dependencies and CAS promotes if requested]
```

Report generation 的 Generating → Completed/Failed/Cancelled 结算与渲染 Attempt 独立。Completed 需全部必要输出、可靠提交、合法生成认领和必要证据；可选文件缺失明确记录，不用旧附件补齐。迟到文件或旧 Worker 不可覆盖原正式结算；提交未知时恢复原请求、文件 CommitOperationId 与报告结算，不重新生成新责任。异步渲染及文件写入不持有长事务。预览使用同一渲染能力，按其临时数据契约管理，不作为正式报告；默认正式化时重新核验并渲染。若未来复用已生成预览文件，必须验证实际内容及完整正式提交契约，不能改 IsPreview 即正式。

**报告修订：** 新内容使用新的 FormalReportId；记录实际前序与原因，不覆盖原不可变文件。历史读取原文件，不以当前模板重渲染冒充原件；渲染可能因字体、分页、元数据及环境产生不同字节，不承诺位级一致。没有明确长期序列唯一性规则，不新增 ReportSeries。新报告不自动撤销旧报告、继承审核签名或释放证据；特定当前报告提升失败仍保留实际成功生成事实。

**逻辑事务 RT-TX-01～11：** RegisterGenerationRequest、FreezeReportBasis、AdmitFormalReport、ClaimGenerationAttempt、CommitReportArtifacts、FreezeReportEvidence、SettleReportGeneration、PromoteReportOutput、SettleGenerationFailure、ReconcileGeneration、ReleaseGenerationProtection。Scope 提升由实际所有者执行；报告文件及证据不完整不能正式结算。生成临时保护先交接正式必要保护再解除。

## 外部交付与独立真实效果

```text
DeliveryOperation [AR]
├── Stable DeliveryRequestId / OperationId / RequestOwner
├── SourceReference（FormalReport 或获授权的 Artifact）
├── DeliveryContentSnapshot
├── DeliveryTargetSnapshot
├── DeliveryContractSnapshot
├── ActionIntent / Admission
├── Lifecycle / DeliveryKnowledge
├── ActiveAttemptReference / CancellationRequest?
├── DeliverySettlement?
└── ConcurrencyVersion
```

交付单元建议对应一个可独立核对的外部效果；多文件批次只有具备明确整体或逐项契约时作为一次责任。正式报告可有多个交付操作，独立导出科学 Artifact 不需要虚构 FormalReport。是否必要由实际父消费契约决定；可选失败不一定阻碍节点成功，但不可遗弃真实待核对责任。报告生成、报告文件、外部交付结果均独立；交付失败不重算或重扫，不改写已经完成的生成事实。

**冻结实际依据：** 固定实际内容、文件名、目标身份、路径/外部业务定位、参数、成功契约及实际适配器版本和能力；默认打印机、连接目标或当前报告变化不静默改动原实际受理。认证密钥与快照分离，运行时取得合法访问凭证并验证仍为原目标。格式转换产生实际传输内容时，在不可安全重放阶段前固定其 bytes/结构化字段及必要派生依据；不覆盖正式报告。活动交付有独立必要保护，未知期间来源报告撤销或替换不得导致内容丢失。

| Target | 关键真实成功契约与限制 |
| ---------------- | ------------------------------------------------------------------------------------------------------------------------------ |
| FileExport | 受控目录与真实最终目标、可靠写入及内容核验；默认 FailIfExists，CreateUnique 预先固定名称，ReplaceIfExpected 明确授权及版本条件。相同目标文件内容可证明某种目标状态，不一定证明原操作写入发生；需依实际契约判断。 |
| Browser download | 服务器返回成功不证明浏览器持久化或用户阅读；普通下载可用受控读取及审计，不强制建立正式 DeliveryOperation。 |
| Print | 实际打印服务接受、设备处理、纸质输出完成分离；首版候选成功契约为可信作业受理，不宣称物理纸张输出；固定目标、份数、页范围等，部分完成如实保留。 |
| ExternalSystem | 请求传输/接受/实际业务登记分离；HTTP 202 等受理不代表最终 LIMS 登记；固定最终业务成功标准与可核验关联。 |

采用可信 DeliveryAdapter/Registry，按实际能力声明 OperationCorrelation、OutcomeObservation、VerifiedIdempotency、ConditionalPublication、CancellationSupport、PartialOutcomeEvidence。目标类型不等于实际能力；底层 SDK 内部重试也必须满足真实 ReplayPolicy，不能通过任意用户脚本或路径访问绕过权限。Observe 只核对原操作，不再次发送。

**外部执行协议：** 稳定请求 → 冻结实际依据及保护 → ActionIntent / Admission → DispatchArmed → 事务外外部调用 → 追加 ExecutionReceipt → 核对真实结果 → 实际契约结算。Prepared / Admitted / Active / Settled；DeliveryKnowledge 区分传输、受理及实际完成等必要认知，Unknown 非失败终态。成功依据实际冻结契约；Settled 不单独表示成功，可记录 Succeeded / Failed / Partial / NotPerformed 等真实结算。Failed 并不自动无副作用。

请求幂等、派发幂等、外部效果幂等、业务结算幂等独立。本地唯一键、Outbox、CAS 和 Worker 认领不提供外部 Exactly-once。Armed 后无回执首先核对原真实动作；自动重试仅限确认原未执行且排除迟到执行，或已验证目标幂等能力（原实际操作键、同内容、有效时间范围、故障恢复）。不得为重试更换外部幂等键、文件名或原目标。用户主动再次实施新的合法交付是新身份，不伪装技术重试。

Receipt Journal 保存真实来源、原实际 Operation/Attempt、证明范围，处理重复/乱序/冲突；接收旧执行者真实回执与当前控制权分开。人工作业可复用 HumanTask，记录操作者、真实观察及合法权限；未找到打印件不证明未执行，空队列不证明历史未打印。“认为成功”不伪装成 SDK 回执。取消请求、外部实际取消、真实停止与结算分别判断；自然完成与取消竞争时保留实际副作用。默认永久 Unknown 保持原恢复责任；长期未知的例外处置尚未批准，不得直接实施强制处置。

**Workflow 协作：** ReportNode 可组合生成及交付，或独立 DeliveryNode；共享同一业务权威。稳定委托键 NodeExecutionId + DeliveryOutputKey + Occurrence，恢复原操作。节点必要交付未满足不得成功；可选待核对责任如经原契约可靠独立交接可先完成父活动。实际交付成功但输出 CAS 冲突仍保留外部事实；撤回/更正是明确新外部动作，不虚假回滚。文件路径、外部业务记录等真实冲突范围需要相应原子或外部条件控制，不能只以本地操作 ID 防冲突。

**逻辑事务 DL-TX-01～12：** RegisterDeliveryRequest、FreezeDeliveryBasis、EstablishIntent、AdmitDelivery、ClaimAttempt、ArmDispatch、RecordExecutionReceipt、ReconcileDelivery、RequestCancellation、SettleDelivery、ConfirmOwnerSettlement、ReleaseDeliveryProtection。外部调用在事务外；正式结算依据真实回执及实际契约，必要通知可使用可靠 Outbox。首发文件与软件内打印分别按目标能力验收，外部系统接入后置；缺少匹配证据或恢复能力不启用危险自动交付/重放。

## 审核、签署、保存、锁定、发布及撤销

| 事实维度 | 权威 |
| ------------------------- | ------------------------- |
| Generation | FormalReport 的真实生成结算 |
| ScientificEvaluation | 实际科学求值所有者 |
| Review | FormalReport 或具体专业审核事实所有者 |
| SignatureRecord | 既有 Product Security / ES |
| BusinessLock、BusinessSave | 对应业务对象及既有安全系统 |
| Publication / Withdrawal | FormalReport |
| Delivery | DeliveryOperation |
| Evidence | 实际 Evidence Owner 与 BC-07 |

这些事实不构成 Generated → Reviewed → Signed → Saved → Published → Delivered 的强制线性状态机。QC False 仍可能按明确可接受偏差契约由有权人员接受报告，但原 EvaluationRecord 保持 False；不可豁免条件不得由审核权限覆盖。

**ReportReview** 是不可变审核决定，归 FormalReport 或相应实际业务权威，不升格 AR。固定实际 ReportId、文件清单、输入快照、必要证据、审核范围、操作者、决定、理由及适用签署关联。Accepted / Rejected / ChangesRequested 是候选真实决定，Pending 属于请求等待。多次审核追加实际决定，并按照真实产品规则判断当前资格；新报告不能自动继承旧审核。Workflow HumanTask 管理人工请求/等待/响应，用户点击完成不替代审核记录、真实签署或最终业务结算。

**复用现有 ES：** 现有用户、权限、真实电子签名及 Audit Trail 为唯一安全权威；不新建签名引擎、签名策略、中央审批平台、用户系统或审计系统。实际业务所有者定义业务对象、操作、修订和必要签署范围，安全系统提供实际授权/签署要求及可信记录。业务资格与授权同时满足，后台恢复不能替用户签署。

```text
SignedBasis（实际业务所有者冻结）
    BusinessOperationId + OperationKind
    SubjectId + SubjectRevision
    ActualContentReferences + RelevantContentDigests
    EvidenceManifestReference + SignatureScope + ActualDecisionBasis

SignatureBinding（真实关联）
    Existing SignatureRecordReference
    + exact SignedBasis and operation
```

仅 SignatureId 或本地 Hash 不能证明 ES 真正绑定了实际内容。实际签署前须冻结完整必要依据并建立可靠保护；业务并发版本、被签署修订、操作 ID、真实签名 ID 分离。审核签名不得未经验证直接用于发布或其他操作。签署成功后业务 CAS 冲突保留真实签署和原证据，不继承到新修订。只有原业务操作/对象/实际内容/修订/范围仍一致、提交资格仍有效、既有 ES 允许且保护仍成立，才允许继续原业务结算；已经合法终止的操作不重开。签署未知时查询原实际 ES 操作，不自动代替用户签署或转 STD。非 Artifact 证据由实际业务域冻结与保留；报告证据、签名证据、交付保护责任独立。历史签署存在与当前能否完整验证签署内容不同；损坏恢复使用原内容协议，不重新渲染冒充历史签署内容。

**BusinessLock：** 与数据库锁、执行 Claim 及科学内容不可变性分离。锁定/解锁必须明确对象、作用范围与真实授权/签署依据；解锁不能允许覆盖历史业务修订、Artifact 或已签署文件。锁定期间合法真实回执、安全停止与恢复结算仍需保存；不得借锁定掩盖已经发生的外部事实。

**BusinessSave：** RuntimePersistence、DraftPersistence、BusinessSave 三种含义分别表达。真实采集/科学计算、检查点及原始数据的持久化不依赖用户点击 Save；正式业务保存固定实际对象、修订、操作者、证据及必要 SignatureBinding。Task 执行已终态可合法业务保存、审核、报告或签署，不重新运行原执行；独立重处理或新采集使用新业务范围。Reporting 不替 Task 写入 Saved 状态。

**Publication / Withdrawal：** 候选状态 Unpublished / Published / Withdrawn，真实发布/撤销记录由 FormalReport 管理。必须满足实际生成、科学输入、必要审核、安全、签署、证据及提交资格。报告生成不等于发布；当前分析报告可以与正式已发布报告不同。若产品要求唯一有效发布版本，需要明确实际作用域权威及原子唯一性约束（当前未决定 ReportSeries）。交付是否要求已发布由实际目标契约决定，内部校对可能允许未发布报告。撤销保留原生成、发布、签署及必要历史证据；不能自动认定实际外部交付已撤回。修订创建新正式报告，前序关系不自动替代或撤销旧报告。MVP 建议撤销后重新出具走新修订，实际重新发布规则仍待确认。

**STD / ES：** 共用科学数据完整性、事实真实性、核心业务模型及保护机制。具体权限、锁定、签署、审计和发布要求依据实际旧产品能力；不能预设所有 STD 无审计或所有 ES 操作必须签名。不得因模式/许可证变更或版本回退解除已有保护。必要 ES 失败不能静默降级为 STD。

**Audit Trail：** 复用既有体系，结构化关联实际操作、对象修订、人员、理由及结算。Domain Record、Audit Trail、SignatureRecord、TechnicalLog 不是互相替代的权威。依实际安全契约判断审计是否必须先行或原子成立；不能无条件假设异步补记合规。不可逆动作已经发生时真实事实和必要恢复责任必须保留。敏感凭证及大科学 Payload 不无必要复制进审计。

**Workflow & Task：** 上游专业委托只持实际业务结算或签署关联，不复制安全权威；人工审核完成、科学判定、正式保存、发布和交付节点各按真实专业契约结算。上游取消不删除已发生签名或发布；签署成功业务未知不能提前完成必要发布节点。

**逻辑事务 BS-TX-01～13：** RegisterBusinessOperation、FreezeOperationBasis、ProtectRequiredEvidence、AdmitSignedOperation、RecordSignatureEvidence、CommitReview、CommitBusinessSave、CommitLockChange、CommitPublication、CommitWithdrawal、ReconcileSignedOperation、SettleEvidenceResponsibility、ConfirmOwnerSettlement。人机交互及外部签署调用不持有长事务；共享事务资源优先，跨资源先可靠保护原实际内容、记录真实签名，然后验证原权限、签署适用性与业务资格并结算。签名/业务/审计结果未知分别核对原责任。无真实内容绑定、查询、历史验证及可靠审计能力的必要 ES 路径不得正式启用。

**BC-08 实现待验证：** ReportTemplate 格式及实际渲染数据接口、图谱/字体资源、首批文件格式、报告编号/修订/发布唯一性、打印与文件系统真实能力、LIMS 成功契约及 ES 实际签署、审计和锁定接口。PDF 是候选格式而不是唯一已确认格式。内嵌 PDF 数字签名与独立业务签名记录必须区分；若改动文件字节，则需要新不可变文件及真实签署范围，具体业务身份尚待验证。没有宣称既有 ES 已满足这些要求或已经取得监管合规认证。
