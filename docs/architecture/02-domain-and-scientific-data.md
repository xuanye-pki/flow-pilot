# 领域与科学数据架构

## 事实由谁写入

| BC | 聚合或边界 | 权威事实 |
|---|---|---|
| Workflow | WorkflowDefinition、WorkflowDefinitionRevision、WorkflowInstance、ExecutionScope、NodeExecution、IterationSet、IterationItem | 发布定义与固定执行计划、工作流控制、成员准入与结算、工作流作用域输出 |
| Samples | 聚合目录待裁决，见下节 | 物理样品身份、实际制样谱系、可复用样品表、实例局部输入及其修订 |
| Methods | Method | 方法配置、修订与发布；手动保存才能把批内调参形成方法库新版本 |
| Measurement | Task、TaskWorkItem、AcquisitionRequest、Acquisition | 专业测量任务、行执行、逻辑请求、真实采集与每次实际使用的 MethodSnapshot |
| Instruments | Instrument、InstrumentRuntime、InstrumentOperation | 设备身份、占用、准入、操作回执、真实物理安全与恢复 |
| Scientific Processing | CalculationExecution、ReprocessingSession | 冻结计算输入、算法与配置，记录实际计算、科学判定与重处理 |
| Scientific Data | Artifact | 科学内容、可靠提交、来源、保护、完整性与生命周期 |
| Reporting | FormalReport、DeliveryOperation | 报告输入和生成、审核与发布、文件及打印交付结果 |

EXT-01 拥有真实授权、签名与审计记录。当前输出归发布该结果的实际分析作用域所有。设备动作完成、数据完整、计算成功、结果成为当前输出、报告获准交付是分别成立的事实。

## BC-02 已确认行为与待裁决边界

基础样品表可复用。每个分析任务固定自己的初始表快照，局部修改只影响该任务。一行输入的修改不得污染基础表或其他任务，也不能改写已冻结的采集、制样或计算事实。行用稳定身份和分析作用域定位，显示行号用于操作员识别。稀释倍数等数值在样品表中作为自定义输入字段填写，由计算显式绑定并冻结实际用值。

Replicates 沿用等价物理派生语义，Measurements 沿用采用不同分析配置的物理派生语义。计划展开行与实际发生的制样分别记录。两类规则以外的分样由用户登记为不同样品，需要表达关系时可用自定义字段，例如“来源样品编号”。系统不会凭相同字段推断正式制样谱系、统计独立性或分组权重。

| 设计方案 | BC-02 聚合目录 |
|---|---|
| 制样操作和行各自承担一致性责任 | Sample、PreparationOperation、SampleTable、SampleTableRow。AnalysisTableInstance 是有作用域的协调模型。 |
| 分析表实例承担局部修改的一致性责任 | Sample、SampleTable、AnalysisTableInstance。此方案还列有一个未明确的聚合，制样操作及独立行修订的责任分配也未明确。 |

**业务行为已确认，聚合目录待裁决。** 实现制样与分析行写入契约前，需要明确谁受理并恢复实际制样、谁仲裁行修订、谁提交实例局部修改，以及它们如何保持快照一致。两种方案都须支持多个任务共享同一物理样品事实，又各自独立编辑分析输入。

### 裁决样品聚合需要哪些事实

ADR-090/091 分别给 Sample、PreparationOperation、SampleTable 和 SampleTableRow 独立写入责任。AnalysisTableInstance 在这套方案中提供实例身份，把初始快照和局部补丁组合起来。ADR-107 的目录把它列成根，保留 Sample、SampleTable，并留下一个名称未明的位置。两个原有根的职责因此都要重新定位，填上一个名称仍不足以确定事务边界。

| 用于区分两种方案的操作 | 两种方案都必须交出的结果 | 仍需决定的写入责任 |
| --- | --- | --- |
| 计划三份，操作者只确认实际制得两份，然后连接中断 | 只登记两份真实产物，重试能找到原制样操作；另一个任务可按身份看到已制得的样品 | 谁按稳定操作身份受理、去重并恢复未完成的制样 |
| 两个任务从同一基础表启动，分别修改同一行的稀释倍数 | 每个任务保留自己的输入；冻结的计算仍能查到当时数值 | 谁检查基础行修订与实例补丁版本，写冲突按哪个边界仲裁 |
| 导出初始表快照时另一行的类型或单位改变 | 同一个快照中的字段定义、成员及行值对应同一一致依据 | 表级变更、行级写入和实例冻结如何协作 |

### 五种权威如何拆开

“谁拥有这条浓度结果”需要拆成五个可核验的问题。BC-06 通过 CalculationExecution 记录实际计算。专业执行器在受理后调用算法并向 BC-06 结算。所属分析作用域决定何时发布当前结果。Scientific Data 管理结果内容与保留生命周期。既有安全系统提供授权与签署，实际业务提交仍由业务所有者完成。这些权责可以共享 PostgreSQL 事务资源，数据库外键本身无法表达它们。

建立新模型时先区分四类变化：身份由所属域建立，配置由编辑作用域修订，已发生的事实追加核对证据，作用域状态按版本受控推进。由此可以解释几项容易误读的裁剪：

| 模型问题 | 保留下来的边界及原因 |
| --- | --- |
| 为什么保留扫描请求、实际采集和 Artifact 三个身份 | 一次逻辑请求可由导入满足；实际扫描也可能已经发生却没有完整数据；同一份原谱可用于多次计算。三个身份分别回答需求、发生与内容。 |
| 为什么方法开发无需另设 MethodDraft | 可编辑 MethodConfiguration 足以承载开发，发布版本固定可复用配置，采集和计算各自冻结实际参数。三者的可见范围与写入时机已有明确归属。 |
| 为什么校准曲线和报告文件都可用 Artifact | 它们都需要不可变内容、来源和保护。拟合是计算事实；报告另有正式生成、审核、发布与交付责任，分别由处理域和报告域承担。 |
| 为什么没有统计权重、QC 和人工签名的通用规则聚合 | 权重属于统计观察单位和算法契约，QC 以实际输入产生正式判定，签名由既有安全系统绑定操作与内容。三者的执行和证据要求不同。 |
| 为什么状态不能压成一个“成功” | 扫描已发生、只收到部分波长点、该算法仍可消费、QC 未通过、报告已保存可以同时成立。每个状态分别依据回执、覆盖、算法契约、判定及业务保存事实查询。 |

## 从采集到正式输出

1. Measurement 记录原采集、仪器、实际方法快照和数据覆盖范围。一次实际扫描有独立身份。用户取消一行后，已收到的部分光谱及其实际覆盖范围仍可追溯。
2. Scientific Data 按稳定的 CommitOperationId 接收、封闭并校验内容。原始光谱写入 Server 受管目录并确认可靠后，在 PostgreSQL 中登记 Artifact、存储关联及提交记录。文件已写而登记未完成时核对原提交；登记成功而应答丢失时返回原 ArtifactId。内容摘要用于校验，内容相同的两次扫描仍是两个产生事实。
3. Scientific Processing 冻结实际输入 Artifact、字段值与修订、处理配置和算法版本。正式计算须保留输入保护。校准曲线也是有独立身份的正式科学结果。重新计算产生新计算记录，原采集和历史结果可继续追溯。
4. 输出所有者核验真实依赖修订、必要保护及完整 OutputManifest，以版本比较并更新（CAS）提交 CurrentOutput。输入已变时保留旧计算事实，并拒绝把它提升为当前有效输出。Artifact 本身没有全局“当前”标志。
5. 报告和签署活动冻结所需 EvidenceManifest，包括实际文件、输入修订、曲线与必要的非 Artifact 业务证据。内容由 BC-07 保护，非 Artifact 证据由实际所有者保存。正式引用先建立保护，再提交引用；引用提交结果未知时保持保护。保护与删除认领必须互斥。原始数据禁止普通自动回收。

## 定量与报告的追溯规则

首发既支持选用 Flow Pilot 历史批次的曲线，也支持同批先测标准组、拟合后测未知组。方法规定哪些标准点必需、数量与覆盖是否足够。拟合记录实际用点、排除项及原因。选用历史曲线时展示其来源仪器；系统不以仪器身份限制使用或要求额外确认。未知样品结果独立记录测量仪器和实际曲线身份。

运行中修改扫描参数生成仅本批可见的快照，覆盖本批所有尚未扫描的行。按方法规则重新检查当前曲线，满足条件即可沿用。先前浓度结果保留原依据。报告从冻结的科学结果取数，支持按模板生成、导出和打印。留存正式文件，避免用新模板重渲染冒充历史报告。

**待设计或实测。** 文件编码与耐久性条件、保护与删除的事务实现、动态依赖与输出提交的原子性、实际证据保留期限、首批算法容差及黄金数据集。未满足安全门禁的物理回收路径保持禁用。

## 层三 · 样品事实与分析作用域

实线表示已确认的业务关系。虚线表示实例局部修改由哪个聚合提交仍待裁决。两个任务读取同一物理事实并独立保存行修改。

```mermaid
flowchart TB
  Table["基础样品表与稳定行身份"] -->|冻结| Snap["一致的初始快照"]
  Snap --> A["分析任务 A 的局部输入"]
  Snap --> B["分析任务 B 的局部输入"]
  S["真实物理样品与已发生的制样"] -->|稳定身份| A
  S -->|稳定身份| B
  A -->|冻结实际用值| M["采集或科学计算"]
  Row["行级修订权威 · 方案一"] -.-> A
  Instance["实例聚合 · 方案二"] -.-> A
```

## 建立聚合与专业权威的依据

聚合按独立并发控制、事实写入或未结算责任划分。高频遥测、历史尝试、全部后代和大型光谱数组分别持久化，不随根对象整体加载。

| 索引 | BC | Aggregate Root | 独立一致性边界 | 审查结论 |
| ----- | --- | -------------------------- | ------------------------- | -------- |
| AR-01 | 01 | WorkflowDefinition | 定义身份、编辑头、默认发布关系 | Keep |
| AR-02 | 01 | WorkflowDefinitionRevision | 单份拓扑、校验、发布冻结 | Simplify |
| AR-03 | 01 | WorkflowInstance | 根级运行、控制、预算及根结算 | Keep |
| AR-04 | 01 | ExecutionScope | 实际区域调用、准入与出口责任 | Simplify |
| AR-05 | 01 | NodeExecution | 逻辑节点、尝试、输出及结算 | Keep |
| AR-06 | 01 | IterationSet | 成员准入、封闭、集合结算 | Simplify |
| AR-07 | 01 | IterationItem | 实际成员、Scope 委托、成员结算 | Simplify |
| AR-08 | 02 | Sample | 真实物理身份、来源及使用约束 | Keep |
| AR-09 | 02 | SampleTable | 可复用表结构及组织修订 | Keep |
| AR-10 | 02 | AnalysisTableInstance（候选根） | 局部快照及修订的行为已定，聚合地位待裁决 | 待裁决 |
| AR-11 | 02 | 未裁决 | 制样操作与行级事务归属尚待确定 | 待裁决 |
| AR-12 | 03 | Method | 方法编辑头、配置及发布 | Keep |
| AR-13 | 04 | Task | 专业任务控制、成员封闭及根结算 | Keep |
| AR-14 | 04 | TaskWorkItem | 专业成员职责、专业活动及输出 | Simplify |
| AR-15 | 04 | AcquisitionRequest | 逻辑采集需求、尝试预算及满足结果 | Keep |
| AR-16 | 04 | Acquisition | 真实物理发生、实际快照与数据完整性 | Keep |
| AR-17 | 05 | Instrument | 长期设备身份、配置及能力 | Keep |
| AR-18 | 05 | InstrumentRuntime | 设备安全、占用、AuthorityEpoch | Keep |
| AR-19 | 05 | InstrumentOperation | 真实设备动作、回执及恢复 | Keep |
| AR-20 | 06 | CalculationExecution | 正式计算、冻结实际依据及完整结果 | Keep |
| AR-21 | 06 | ReprocessingSession | 独立重处理范围及当前分析修订 | Keep |
| AR-22 | 07 | Artifact | 不可变内容、保护与数据生命周期 | Keep |
| AR-23 | 08 | FormalReport | 实际报告生成、审核及发布 | Keep |
| AR-24 | 08 | DeliveryOperation | 外部交付副作用及真实结算 | Keep |

| 事实或状态 | 唯一写入/结算权威 | 不应出现的重复权威 |
| --------------------------------------------------------------- | ----------------------------------- | ------------------------------------ |
| WorkflowDefinition、Revision、Instance、ControlFlowDecision | BC-01 | 专业 TaskExecutor 修改 Workflow 状态 |
| Activation、Attempt、HumanTask、Scope、Iteration | 实际调度者；工作流内由 BC-01 控制 | 中央第二调度器 |
| Sample、物理谱系、表组织 | BC-02 | 行、采集直接代替物理身份 |
| 实例局部输入及表修订 | 样品域的实例局部输入；编辑受实际分析范围约束，聚合地位待裁决 | Task/Workflow 另存同义可写表 |
| MethodConfiguration、PublishedMethodRevision | BC-03 | Measurement 修改方法库 |
| Task、TaskWorkItem、AcquisitionRequest、Acquisition、MethodSnapshot | BC-04 | Workflow 或 Instrument 构造虚假采集 |
| 实际仪器状态、物理占用、InstrumentOperation、设备回执 | BC-05 | 多调度者分别占用同一设备 |
| CalculationExecution、ProcessingConfigSnapshot | BC-06 | ReportRenderer 重算正式科学值 |
| ReprocessingSession | BC-06 | 重开历史 Workflow/Task |
| ResultCollectionManifest、EvaluationRecord | 实际集合或正式求值所有者 | 全局接受集合或 QC 状态覆盖 |
| Artifact、科学 Payload、保护、保留及处置 | BC-07 | 生产者级联删除共享数据 |
| OutputSlot、CurrentOutput、OutputManifest | 实际分析范围或公开输出唯一所有者 | Artifact.IsCurrent 或全局 CurrentResult |
| FormalReport、ReportReview、Publication、Withdrawal | BC-08 | 生成即发布或签名即发布 |
| DeliveryOperation | BC-08 | FormalReport 全局 IsDelivered |
| SignatureRecord、AuditRecord、授权 | EXT-01 | 新建签名/审计权威 |

## 样品身份、制样与物理谱系

1. **身份严格分开**：`SampleId`（真实物理单位）、`SampleCode`（有作用域的业务编号）、`RowId`（分析组织）、`IterationItemId`（准入成员）、`AcquisitionId`（真实采集）互不替代；容器转移不必创建新 Sample，真实独立分装/稀释/混合按契约产生新身份。
2. **计划 ≠ 实际**：配置 Replicates 并插入三行不证明已物理产生三份。人工确认两份，则只能记录两份真实产物和第三份合法失败/未决状态。
3. **Replicates/Measurements 沿用原业务术语**：前者为等价物理派生，后者为采用不同分析配置的物理派生；同一物理样品多次扫描属于多个 Acquisition。
4. **物理谱系不等于统计分组**：多个来源混合需要实际来源参与、数量和证据；共享父样品不能自动推断统计独立性、权重、平均或 QC 接受集合。
5. **制样 Unknown 必须核对原操作**：无法确认已受理的线下分装是否完成时保留原 `PreparationOperation` 及可能的使用限制，不得在任务超时、客户端取消或数据库回滚后盲目再制。
6. **真实制样事实与分析行提交分离**：实际派生已经发生，即使后续 Row 绑定失败也不能抹去物理事实。样品数量要区分计划、预留、实际产出、实际消耗和可用量；不强制建设完整库存 ERP。
7. **SampleRole 是分析上下文的角色**：Blank/Standard/Unknown 不应变成 Sample 的全局永恒身份属性。

## 分析表、局部修订与一致快照

1. **基础表、实际实例、行三层隔离**：`SampleTable` 可复用；每个分析实例冻结自己的 `SampleTableSnapshot`；实例局部输入通过 `InitialSnapshot ⊕ LocalPatch` 取得。W1 的字段编辑/排除不传播至 W2 或基础表；但两者共享真实 `SampleId` 的物理事实。
2. **行编辑需要独立的并发保护**：普通行编辑不应竞争整个大表版本；表级 Schema、成员组织、单行 RowRevision 和实例 PatchVersion 分离。独立行并不免除跨行/Schema/快照的一致性协议。
3. **行地址带作用域**：`(AnalysisTableInstanceId, RowId)` 不能退化为全局 RowId；`RowSubject` 区分 PhysicalSample、PlannedPreparation、ScientificData。计划行绑定真实派生产物必须保留原计划、制样及关联修订，不改变已经冻结的其他执行对象。
4. **Input/Output/Expression 不同写入权威**：Input 保存来源与类型化值；Output 是只读科学结果引用；Expression 由统一引擎计算。`Null`、缺失、零及默认值不能混同。显示顺序、精度、重命名不改变科学值或 FieldId。
5. **实例 Patch 不等于 Event Sourcing**：建议 Copy-on-Write 与物化当前覆盖；不要求回放全部历史 Patch，不允许任意 JSON 路径修改正式输出或物理样品；默认不自动 Rebase，也不隐式写回基础表。
6. **快照必须有一致性证据**：普通分页查询拼接不能冒充同一时点的完整 Snapshot。可使用一致性读取视图或固定不可变成员/RowRevision Manifest 后分批物化；尚未完整的快照不可用于正式分析。多表需要共同一致性时须显式协调。
7. **候选、准入、科学接受与输出互不等价**：SampleGroup/Row 组织候选；IterationSet/Item 负责实际准入与 Seal；AcceptanceSet 由实际科学消费者确定；OutputManifest 由输出 Owner 发布。UI 过滤、重排不改变已准入成员；Exclude 不是 Cancel 或科学 Reject。
8. **多表与全局结果**：使用显式 TableAlias、作用域地址及合法依赖；GlobalResultTable 不是独立全局 Current 数据中心；不能形成第二可写科学事实副本。

## 方法配置、版本与实际冻结

唯一主要 AR：Method。当前可编辑头指向不可变 ConfigurationRevision；PublishedMethodRevision 是明确校验、授权发布的不可变记录，不默认独立 AR。配置修订、正式发布版本、并发版本、实际执行快照均不相同。MethodLifecycle 可为 Active / Archived；发布存在与否独立；不引入 MethodDraft 或强制将方法开发绑定 WorkflowInstance。普通 UI 编辑/预览不产生大量正式发布，正式执行前必须建立可靠有效配置依据。

- AcquisitionConfiguration 与 ProcessingConfiguration 分离：前者为类型化采集模式及科学参数，后者是纯科学 ProcessingPipeline 和参数/校准/QC 绑定。SDK 参数不直接成为方法脚本。
- MethodParameterDefinition 稳定 key、类型、单位、必要性、范围、覆盖许可。配置基础校验、工作流固定契约兼容、设备真实能力、科学适用性是不同层次；不静默夹紧波长等参数。
- MethodBinding：Fixed 固定依据；CurrentConfig 明确实际权威来源，ScopeLocal 默认局部，LibraryCurrent 仅显式授权；ExplicitUpdate 用合法版本保护命令采纳新依据。已受理采集不因当前方法修改被换绑。
- 处理参数覆盖顺序：MethodDefault < ExecutionContext < SampleOverride < CalculationOverride。采集参数不被 CalculationOverride 支配；每次采集特殊覆盖必须显式核验，具体附加层级仍待最终工程规范。Unspecified、Set、Clear、Pending、Invalid 区分，高优先级非法不静默 fallback。动态字段必须显式映射。
- ConfigurationResolver（应用协调 + 纯规则）按用途解析实际有效配置、关键覆盖来源、依赖及版本；先冻结依据并保护、后权威复核/受理；不返回混版本结果。不形成真实 Acquisition 或 CalculationExecution。
- 参数应用范围（Current/Future/Group/Selected/All）与重算范围独立，现有目标固定清单及版本，Future 明确未来规则。处理参数更新不触发物理扫描。
- 每次真实 Acquisition 独占 MethodSnapshot（Measurement 所有）；每次正式 CalculationExecution 固定 ProcessingConfigSnapshot（Scientific Processing 所有）。内容可去重而身份不可合并。请求参数、受理前冻结参数、设备回执真实观察参数独立，差异追加证据不改原快照。历史导入缺失配置不能用当前方法补造。
- 发布固定配置、静态算法/模板/函数/单位契约及适用条件；动态输入在实际执行时解析。校验 stamp 与实际修订绑定，PublishCurrent CAS；若允许历史指定版本，明确指定而非发布错版本。必要签名/审核复用既有 ES，内容变化不继承旧签名。
- 配置变更失效按真实依赖判断；固定历史事实不改。保存、发布、采纳、局部修改及冻结为短事务，批量目标明确、幂等及冲突可恢复；不默认自动合并不同 JSON 路径修改。

首发运行中修改扫描参数只产生批内快照，适用于全部未扫描行；显式手动保存才会形成可供外部使用的方法新版本。

首发自定义工作流按发布修订中的 `processing.processingConfigSnapshot` 执行。每个处理节点只有一个正式计算身份，`CalculationInput.SampleInput` 只记录该节点使用的确认值及来源行与输入修订。`CalculationExecution.Config` 保存冻结步骤及解释器依据；`CalculationExecution.Provenance.Steps` 按原步骤顺序记录实际 Processor、解析器、语义与函数版本。`WorkflowRegistrationExecution.Steps` 以计算和步骤标识关联选中输出；中间值只保存在计算产物。恢复先核验原计算的已提交产物，无产物且原实现不可用时保留阻塞诊断。独立重处理仍按 `configId` 和显式光程使用 v1；无量纲旧记录只在响应显示中省略单位，不改原产物。

## 数据绑定、科学值与消费资格

| 模型 | 含义 | 权威 |
| --- | --- | --- |
| `BindingDefinition` | 已发布时声明消费什么、来源、选择、缺失及转换契约 | 定义/配置所有者 |
| `ResolvedInputManifest` / `ExecutionInputSnapshot` | 一次真实活动**实际**消费的固定输入、配置、来源和修订 | 实际活动 Owner |
| `OutputManifest` / `CurrentOutputReference` | 完整端口发布事实和特定作用域的当前输出指针 | 对应作用域 Output Owner |

1. **引用维度正交**：`Fixed/Dynamic` 是解析方式；`Retaining/Historical` 是保留语义；`Preview/Provisional/Committed` 是正式性；`Present/Absent/Pending/Failed/...` 是可用性；`Current/Stale/Unverified` 是动态有效性。不能压成一个 Status。
2. **作用域显式**：允许根、局部、祖先、当前迭代、前轮显式 Carry、已声明导出、正式集合及授权外部范围；禁止 GlobalCurrentSample、跨迭代偷读或按显示列名/行号推导绑定。
3. **正式消费必须冻结实际依据**：将 Dynamic 来源解析为本次固定 Artifact/Revision，保留真实来源、解析修订、转换/函数/算法版本、必要保护；不能在一个计算中混用不同版本的校准系数、坐标及数据。
4. **可用性不靠 `null` 模糊处理**：`Present([])`、显式 `Null`、`Absent`、`Missing`、`Pending`、`Failed`、`Unavailable` 及拒绝原因有不同含义。可选字段何时可以转为 Absent 取决于明确契约。
5. **DependencyManifest 是权威依据**，Fingerprint 是校验摘要而非替代。对动态依赖保存 FollowCurrent 实际版本；即使 `10→20→10` 值回到原值，也不能忽略业务修订历史（ABA）。
6. **OutputSlot ≠ Artifact**：Artifact 不可变且无全局 `IsCurrent/IsStale`；CurrentOutput 是作用域关系，最后发布、最新尝试和可正式消费的当前结果不等价。
7. **原子完整输出清单**：一次正式输出必须提交全部端口及 Optional Absent 的完整 Manifest，不能遗漏旧可选端口而使其残留。
8. **Output Promotion 的联合门禁**：实际 Owner、完整 Manifest、可靠数据、有效执行权/Fence、权威依赖版本、必要引用保护、Publication CAS 必须在可信提交协议下共同成立。**单独的 OutputSlot CAS 不够**；跨资源读到的远端 Revision 也不构成天然原子证明。
9. **失效不是重跑**：按真实 FollowCurrent 依赖传播 Stale；不沿 ControlFlowGraph 隐式重新执行设备、人工或历史终态工作流。纯计算自动重算仅在明确契约下合法。

**边界**：共享数据协调能力可服务 Workflow、独立 Task、Standalone Calculation、ReprocessingSession；不创建中央可写科学数据聚合或强依赖 WorkflowInstance 的 BindingResolver。

### 类型、单位与科学适用性

- `TypedValue` 用于标量、Quantity、结构、引用及集合等类型化值交换。`DataTypeContract` 是稳定科学语义与 Schema；两者不是统一业务聚合，也不能用普通 CLR `double` 类型代替科学含义。
- `Quantity` 至少保留 Magnitude、Unit 和必要 `QuantityKind`。**Dimension 相同不意味着 QuantityKind 可互换**：波长 ≠ 光程；透射率 ≠ 吸光度 ≠ RSD；质量浓度到摩尔浓度需要显式摩尔质量。
- `UnitRegistry/UnitService` 处理可信、版本化的表示单位转换；改变科学意义的转换交由可信科学函数或 Processor。大型 Spectrum 用科学描述 + 高效数组 Payload，不逐点实例化 Quantity。
- `PortContract` 正交描述 Required/Optional、Single/Collection、Min/Max Cardinality、Nullability、DataType/Schema、Unit/QuantityKind 以及必要科学约束；类型兼容不证明真实光谱适用性。
- `DynamicFieldDefinition` 使用 `Input/Output/Expression`：只有 Input 在授权下修改；Output 只读绑定正式结果，Expression 按同一表达式体系求值。不为每个单元格创建 CalculationExecution 或 Artifact。
- 复用既有 `ExpressionEngine` 与可信 `FunctionRegistry`；版本、纯函数、无危险副作用、资源预算、数值精度和必要依赖必须受控。复杂光谱处理/拟合/统计由 `ScientificProcessor` 承担；不再创建 QC/统计/单位/科学值通用规则聚合。

- 条件结果是 **True / False / Unknown / Error**；Unknown 不默认 False，Error 不默认 Null，Pending 不能伪造为数值零。
- 正式 QC 保存实际表达式、函数版本、输入依赖、逐项评价与组合依据；`EvaluationRecord` 是实际科学评价证据，`ControlFlowDecision` 是另外的控制流事实。
- **QC Fail 是科学业务结果，不等于执行失败**；显示舍入不应改变真实判断值，除非科学方法明确要求先舍入。

**四层兼容检查**：结构/Schema → 单位/量纲/QuantityKind → 科学适用性 → 消费资格（正式性、有效性、授权、保护）。

## 作用域输出与跨域引用

| 输出 | 所有者 |
|---|---|
| Workflow / Node 公开输出 | Workflow |
| 工作流作用域样品表的计算结果 | Workflow 分析范围 |
| Task 内部分析结果 | Measurement |
| Task 作用域样品表计算结果 | Measurement 分析范围 |
| 独立 ReprocessingSession 输出 | Scientific Processing |
| 报告生成正式输出 | Reporting |
| Artifact 实际内容 | Scientific Data |

```mermaid
flowchart LR
  C[CalculationExecution C1] -->|产生| A[Artifact A1]
  T[Task Output Slot] -->|当前输出| A
  W[Workflow Public Output] -->|固定引用| A
  R[Formal Report] -->|证据保护| A
  C2[CalculationExecution C2] --> A2[Artifact A2]
  T -.->|后续合法提升| A2
```

Artifact 不能拥有全局 IsCurrent。相同 Artifact 可以是一个作用域的当前结果、另一个作用域的固定历史输入。SampleTableRow 的计算值为正式输出的绑定或只读投影；允许多个值存于同一结构化 Artifact，不强制每个单元格独立数据实体。GlobalResultTable 保留独立于单个样品的分析结果组织语义。

| 关联语义 | 示例 |
| --- | --- |
| Identity Reference | SampleId、TaskId |
| Revision Reference | MethodId + Revision |
| Artifact Reference | ArtifactId |
| Output Reference | Scope + OutputSlot |
| Execution Correlation | OperationId、NodeExecutionId |
| Frozen Snapshot | MethodSnapshot、ProcessingConfigSnapshot |

Fixed/Dynamic 表示数据解析方式；Retaining/Historical 表示保留要求；Preview/Provisional/Committed 表示提交正式性；Current/Stale 表示作用域输出有效性。这些维度独立。

```mermaid
sequenceDiagram
  participant O as 引用所有者
  participant D as Scientific Data
  participant G as GC
  O->>D: 请求保护实际 Artifact
  D->>D: 原子检查删除资格及存在性
  D-->>O: 可靠保护依据
  O->>O: 提交正式保留型引用
  O-->>D: 关联确认
  G->>D: 尝试回收
  D-->>G: 拒绝（保护有效）
```

## 战术示例 · 一次真实扫描由哪些聚合负责

各框是有独立写入权威的聚合，框内实线标出所属实体或快照。跨框虚线按身份关联。即使扫描只留下部分数据，实际发生的物理采集仍须独立记录。

```mermaid
flowchart TB
  subgraph req["BC-04 · AcquisitionRequest 聚合"]
    Q["AcquisitionRequest · 根"] -->|记录本次尝试| T["AcquisitionAttempt · 实体"]
  end
  subgraph acq["BC-04 · Acquisition 聚合"]
    A["Acquisition · 根"] -->|冻结实测参数| S["MethodSnapshot · 不可变快照"]
  end
  subgraph dev["BC-05 · InstrumentOperation 聚合"]
    O["InstrumentOperation · 根"]
  end
  subgraph data["BC-07 · Artifact 聚合"]
    D["Artifact · 根"]
  end
  T -.->|OperationId| O
  T -.->|确认实际发生后关联 AcquisitionId| A
  A -.->|可靠提交后引用数据| D
```

[打开矢量图 · 一次真实扫描的聚合边界](figures/acquisition-aggregates.svg)

## 统一语言与模型角色

术语角色说明：I = 独立身份/真实事实候选（不等于聚合根）；S = 不可变快照或证据；C = 配置/结构/值对象候选；R = 引用或关系；T = 技术机制；E = 复用既有产品概念；V = 业务视图。角色可组合，不确定最终存储方式。

| 规范术语 | 中文 / 角色 | 最小语义及边界 | ADR |
|---|---|---|---|
| Sample | 物理样品 I | 一个真实独立物理样品；不是表行或扫描次数 | 001–003/019 |
| Sample Lineage | 样品谱系 R | 派生事实，非统计分层推断 | 001/042 |
| SampleTable | 样品表 I/E | 分析组织、字段 schema；可复用 | 017–021 |
| SampleTableRow | 样品行 I | 行身份、局部字段值；可无物理样品 | 019–020/055 |
| SampleGroup | 样品组 C/R | 明确成员组织，不负责统计 | 017/041–043 |
| SampleTableSnapshot | 样品表快照 S | 实例初始 schema、成员及值依据 | 021 |
| IterationSet | 迭代集合 I | 一次循环调用的准入与封闭边界 | 023–024/037 |
| IterationItem | 迭代成员 I/R | 本次准入身份及结算，不等于 Row | 023/036 |
| Task | 测量任务 I/E | MeasurementSession 的统一业务名称；批量测量及分析，不是 WorkflowInstance | 048/060/067 |
| MethodConfiguration | 方法配置 C/E | 当前可变采集与处理配置；不引入 MethodDraft | 011–016 |
| MethodSnapshot | 实测方法快照 S | 每次物理 Acquisition 的独立有效采集参数 | 011/014/048 |
| ProcessingConfigSnapshot | 科学处理快照 S | 每次正式计算的有效配置及版本依据 | 014/033/054 |
| Acquisition | 实际物理采集 I | 实际扫描事实；不是包、数据组、导入或 SDK 回调 | 047/052/061 |
| Spectrum | 光谱数据 C | 二维科学 Payload，规则/显式 XY、多组数据 | 030/052 |
| Artifact | 科学数据载体 I | 不可变内容身份、来源与独立生命周期；不等于 Spectrum | 031/053/063/074 |
| CalculationExecution | 科学计算执行 I | 一次正式计算及实际输入/配置/输出事实 | 005/014/032 |
| ProcessingPipeline | 科学处理管线 C | 一次 CalculationExecution 内的纯科学 DAG | 032–034/054 |
| ScientificProcessor | 科学处理器 E/T | 算法扩展执行职责，不负责工作流调度 | 026/070 |
| ExpressionEngine | 表达式引擎 E/T | 现有公式、条件求值能力 | 026–028/043 |
| Quantity / Unit | 物理量与单位 C | 类型、维度、必要科学语义；不强制每数据点包装 | 029 |
| CalibrationCurve | 校准曲线 C | 结构化 Artifact 类型，固定曲线与实际适用依据 | 044–045 |
| OutputSlot | 逻辑输出槽 C | 稳定逻辑输出地址，不是历史结果本身 | 031/035 |
| CurrentOutputReference | 当前输出引用 R | 指向当前正式 Artifact 或集合清单的受控可变引用 | 031/058/073 |
| Output Manifest | 输出清单 C/S | 一次提交的完整端口输出集合，包括缺失可选端口 | 035/073 |
| ArtifactReference / Binding | 数据绑定 R/C | Fixed / Dynamic 解析方式；实际消费时冻结 | 058 |
| Retaining / Historical Reference | 保留型 / 历史型引用 R | 独立于 Fixed / Dynamic 的保留语义 | 074 |
| ResultCollectionManifest | 结果集合清单 S | 实际候选、接受、排除及统计单位映射 | 036–042 |
| GlobalResultTable | 全局结果表 V/E | 现有非单样品结果视图，明确业务作用域 | 057 |
| EvaluationRecord | 正式求值记录 S | 必要实际输入、表达式、版本和判定证据 | 026/028/038–040 |
| WorkflowDefinition | 工作流定义 I | 长期逻辑身份 | 068 |
| WorkflowDefinitionRevision | 工作流定义版本 I/S | 发布后不可变的可执行结构、类型/语义版本及固定依赖 | 068–070 |
| WorkflowNode / Port | 节点定义及端口 C | 定义内部稳定身份和契约，不是执行实例 | 035/068/070 |
| WorkflowInstance | 根工作流实例 I | 一次根执行，固定定义版本，终态不可重开 | 008/068–072 |
| NodeExecution | 节点逻辑执行 I | 一次作用域及轮次内的节点活动 | 069/071–072 |
| ExecutionAttempt | 执行尝试 I | 逻辑活动内的具体尝试，实际恢复可沿用 | 072–073 |
| ExecutionScope | 执行作用域 I | 子调用、迭代、局部数据的身份边界，由独立聚合根承担范围结算 | 069/071 |
| ActionIntent | 操作意图 S | 不可安全重放活动的执行前依据，不证明动作已发生 | 073 |
| ExecutionReceipt | 执行回执 S | 外部实际结果和核对依据，不等于意图或当前结果 | 064/073 |
| ReprocessingSession | 重处理会话 I（逻辑身份） | 独立重处理聚合，不修改原终态执行 | 008/067 |
| HumanTaskNode | 人工任务节点 C | 节点类型；实际等待和响应需要可靠关联、幂等结算 | 059 |
| SubWorkflowNode | 子流程节点 C | 调用固定 Revision 的节点类型，不另建根实例 | 069 |
| TaskNode | 测量任务节点 C | 委托 Measurement 的专业 Task Executor，不重复派发内部范围 | 060 |
| Instrument / Adapter | 仪器与适配器 E/T | 既有设备身份、真实状态、能力映射与安全执行 | 049–051 |
| Report Artifact | 报告文件 I | BC-07 管理的实际文件内容，BC-08 的 FormalReport 管理报告生成、审核与发布 | 063 |
| Delivery | 文件交付 I（逻辑身份） | 独立于文件生成的目标操作及实际结果 | 064 |
| ES / STD | 产品安全能力 E | 复用现有策略、权限、签名和审计，不新建引擎 | 065–067 |
| NodeRegistry / NodeExecutor | 节点扩展机制 T | 稳定类型注册与可信执行，不定义独立业务聚合 | 070 |
| BindingResolver | 绑定解析职责 T | 统一数据和配置解析，非领域实体 | 004/058 |
| Scheduler / Dispatcher / Recovery | 调度执行恢复 T | 持久化状态驱动、信号唤醒、原子认领及恢复 | 071–073 |
| Retention / Reclamation / Archive | 保留、回收、归档 T/C | 保护、资格和安全操作，不强制独立实体/服务 | 074 |

关键命名规则：Definition ≠ Revision ≠ Instance；Node ≠ NodeExecution ≠ Attempt；Sample ≠ Row ≠ IterationItem ≠ Acquisition；Snapshot 描述实际冻结依据，Reference 描述关联，Artifact 描述科学数据身份，Manifest 描述已明确的集合或输出边界。C# 中 Task 命名冲突是技术命名问题，不是重新分裂业务概念的理由。
