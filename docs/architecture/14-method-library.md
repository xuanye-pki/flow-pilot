# 方法库领域模型与数据库设计

**状态**　已完成代码、全新基线迁移、API、工作流处理绑定、前端交互与自动化测试实施（待真实仪器、SDK 与生产权限单独取证）。业务行为按[方法发布决策](../adr/0006-method-configuration-and-publication.md)和[数据库基线决策](../adr/0007-server-database-baseline.md)确定。当前数据库与目标的实施差异记录见第 8 节。

方法库用 **五张业务表** 管理六类方法。方法回答“这是什么方案，适用于哪种仪器”，草稿保存当前编辑内容，发布修订回答“当时选定了哪一版”。实际采集和计算另行记录真实输入。增加方法类型时复用这五张表。

## 1. 领域边界

| 责任方 | 拥有的事实与约束 |
| --- | --- |
| Methods | 唯一写入方法库的模块。Method 是方法聚合根，控制身份、草稿、修订及归档。目录管理归属和名称，个人收藏指向方法。 |
| Instruments | 维护产品型号及档次，通过公共契约提供给 Methods。物理仪器的登记身份、序列号和当前连接不属于方法。 |
| Workflow | 固定采集修订及处理来源，不能改写方法。绑定使用修订 ID，名称、路径、收藏和“最新版本”均不能代替修订 ID。 |
| Measurement | 受理前冻结有效配置，每次实际采集独占 MethodSnapshot。仅 DeviceHost 访问仪器 SDK。 |
| Scientific Processing | 校验实际输入、算法和校准适用性，保存 ProcessingConfigSnapshot、输入及实现版本。重算形成新结果。 |
| AuditLogs | 未来记录必要操作。方法库不另建操作历史表，审计也不能替代正式修订或科学快照。 |

业务模型独立于 UI、SDK 和 PostgreSQL。跨模块通过公共契约读写，由各自所有者执行校验。权限和最终判定在 Server。参见[领域与科学数据架构](02-domain-and-scientific-data.md)、[不变量](12-invariants.md)和[术语表](../../CONTEXT.md)。

### 身份、来源与版本

| 概念 | 例子 | 变化时机 |
| --- | --- | --- |
| 方法 ID | UUID | 创建或另存为时产生，不需要额外业务编号。移动、重命名、发布均不变。 |
| 方法来源 | B 另存自 A 的 V3 | 创建时固定。若复制的是未发布草稿，只能断言来源方法，不能将底稿修订冒充复制内容。 |
| 草稿底稿 | 从本方法 V2 重新编辑 | 记录实际选取的本方法修订，随发布保留。与跨方法另存来源分开。 |
| 发布修订 | 修订 UUID，方法内 V1、V2… | 只有发布才递增。V5 后用 V2 作底稿，下一版仍为 V6。 |
| 并发版本 | 方法、目录或草稿的写入令牌 | 写入时核对，不能用修订号判断草稿是否被他人修改。 |
| 配置格式 | JSON 中的 schemaVersion | 随结构演进，独立于方法发布。多次发布可使用同一格式。 |

## 2. 配置与能力

创建时选定仪器档次、型号和方法类型，三者固定。当前支持的 **Lambda 35 Peak、Lambda 365、Lambda 365+ 均属中端**。高端预留扩展，低端未来按需引入。Lambda 45 不在支持范围。相同档次不意味着同一参数范围或附件能力。

Server 按型号和方法类型提供可用分区、参数定义、处理操作和校验规则。前端按能力显示，服务端拒绝非法组合。型号清单不等于六类方法与三款型号的全组合支持承诺。具体能力以核验过的产品契约为准，未知组合不能默认放行。

| 类型 | 采集或特有配置 | 前处理 | 后处理 |
| --- | --- | --- | --- |
| Scan 光谱扫描 | 波长扫描、基线、循环 | 全部十种 | 空 |
| ScanningQuant 扫描定量 | 波长扫描、定量、校准 | 除 ConvertX、Interpolate、PeakTable | Equation |
| WavelengthProgram 波长程序 | 指定波长程序 | Equation | 空 |
| WavelengthQuant 波长定量 | 指定波长、定量、校准 | 空 | Equation |
| TimeDrive 动力学 | 时间采集、速率 | 除 Difference | Equation |
| ThermalDenaturation 热变性 | 温度程序及采集 | 除 ConvertX | 空 |

表中处理能力来自当前 [MethodProcessingRules](../../src/Modules/FlowPilot.Modules.Methods/Domain/MethodProcessingRules.cs)，用于迁移回归，不代表硬件执行已验证。十种操作为 Smooth、Derivative、Normalize、Arithmetic、Difference、ConvertX、ConvertY、Interpolate、PeakTable、Equation。每链 0–64 步，保留顺序和步骤引用，不能把界面上的 “Processing” 一律解释为前处理。

- `Arithmetic` 支持二元运算（`+`、`−`、`×`、`÷`，参考谱限 `+`/`−`）与一元运算（`log`、`ln`、`sqr`、`sqrt`）；一元运算无需操作数或参考谱，对超定义域输入直接拒绝而不静默裁切，且不与原始纵坐标叠加。
- `ConvertY` 支持 `A ↔ %T` 与反射率族（`%R ↔ K-M`、`%R ↔ log(1/R)`）转换，严禁跨族转换或超定义域裁切；已记录采集预览入口仍仅接纳 `A` / `%T`。
- `Equation` 发布语法门禁（`MethodEquationPreview.IsValidSyntax`）接纳全部 16 个运算符（含 `^`、比较与逻辑运算符 `And`/`Or`/`Not`）及引号参数；离线 CSV 几何预览仍保留其独立的语法与作用域边界。

### 配置组合

| 分区 | 内容与边界 |
| --- | --- |
| 仪器设置、采集 | 复用波长范围、时间或温度程序等强类型组件。仅当语义、单位与约束一致时共用。适用档次和型号取自关系列，运行参数留在配置中。 |
| 样品模板、附件 | 保存方法预设和附件要求。实际样品身份、当次确认值和当前硬件状态另行冻结。 |
| 数据处理 | 公共前处理和后处理链，按类型组合定量、校准、速率等专用设置。处理配置随方法整体发布。校准方案与正式校准曲线结果分别管理。 |
| 输出、SOP | 输出设置、模板依据和操作规程随方案冻结。显示精度不能改变权威测量值。 |

以下是目标格式的最小草稿示意，尚缺发布所需的采集参数。保留 methodType 作为反序列化判别字段，与方法主表核对。草稿和修订共用同一结构。

```json
{
  "schemaVersion": 1,
  "methodType": "Scan",
  "processing": {
    "preProcessChain": [],
    "postProcessChain": []
  }
}
```

不适用的专用分区省略，公共链始终为数组。草稿可以不完整，但不得保存非法类型、错误单位或不支持的步骤。发布前校验完整性、步骤依赖、参数范围、算法及模板版本和静态适用条件。禁止静默截断、补测量值或丢弃未知配置。

按格式版本选择读取器，旧结构在内存中显式转换后再编辑。转换失败或版本未知时阻止不可靠的编辑、发布和执行，保留原文与诊断。历史发布内容不回写。旧版与新基线即便同称 v1，也不能绕过格式识别直接导入。

## 3. 生命周期与操作

| 未归档方法 | 当前草稿 | 已发布修订 | 允许的主要操作 |
| --- | --- | --- | --- |
| 初次编辑 | 1 | 无 | 保存、发布、另存、归档、物理删除 |
| 已发布 | 无 | 至少 1 | 查看、绑定、从指定修订编辑、另存、归档 |
| 有未发布修改 | 1 | 至少 1 | 保存、发布、丢弃草稿、绑定已发布修订、归档 |

创建方法与初始草稿原子提交，不能留下既无草稿又无修订的方法。发布后清除草稿，再次编辑按需创建。覆盖已有草稿须明确确认并校验版本。首次发布前若要放弃整个方案，走删除流程。已有修订时丢弃草稿不回滚名称、目录或发布历史。

- **基本信息**　修改名称、描述和目录不要求发布。历史修订展示发布时的名称和描述。方法名称在同一目录的未归档方法中唯一，忽略首尾空格和大小写，根目录同样适用。不同类型、型号也不能绕过唯一性。
- **目录**　支持多层目录、重命名、移动和方法批量移动。同级目录名唯一，目录与方法可以同名。禁止移入自身或后代。只能删除没有子目录且不含任何方法的目录，已归档方法也占用目录。必要时先恢复、移走再归档。
- **归档**　释放名称，保留目录、草稿、修订与收藏。禁止编辑、发布和新增绑定，已有已发布工作流仍可按原绑定执行。恢复时如发生重名，须在恢复操作中改名或另选目录。已发布过的方案不能物理删除。
- **另存**　新建 UUID 和初始草稿，复制兼容配置并按目标能力重新校验。跨型号或方法类型只能另存。明确提示不兼容项，禁止静默丢弃。新方法首次发布为 V1，不继承原发布历史、批准或收藏。
- **收藏**　按用户和方法关联，移动、重命名和发布均不改变关联。归档时日常列表隐藏，恢复后重新显示。

## 4. PostgreSQL 关系模型

所有业务表位于 `methods` schema。下表默认列非空，标有 `?` 的列允许 NULL。时间为 `timestamptz`，由服务端记录。操作者字段建议存稳定身份引用，由服务端按身份上下文确定，不能信任请求中的显示名。正式身份与安全接入前的技术操作者须区分。

```mermaid
erDiagram
    method_folders o|--o{ method_folders : parent
    method_folders o|--o{ methods : contains
    methods ||--o| method_drafts : edits
    methods ||--o{ method_revisions : publishes
    methods ||--o{ method_favorites : bookmarked
    method_revisions o|--o| method_drafts : based_on
    method_revisions o|--o{ method_revisions : derived_from
```

### 4.1 method_folders

| 列 | 类型 | 规则 |
| --- | --- | --- |
| folder_id | uuid | 主键 |
| parent_id | uuid? | 自引用，NULL 表示根级。禁止等于自身，删除父级受限 |
| name | text | 非空白，同级唯一 |
| library_version | bigint | 从 1 递增，保护目录改名和移动 |
| created_at, updated_at | timestamptz | 创建和最后修改时间 |
| created_by, updated_by | text | 对应操作者 |

### 4.2 methods

| 列 | 类型 | 规则 |
| --- | --- | --- |
| method_id | uuid | 主键 |
| folder_id | uuid? | 引用 method_folders，NULL 表示根目录，删除目录受限 |
| name, description | text, text? | 名称非空白，描述可缺省 |
| instrument_tier, instrument_model | text | 创建时从产品目录校验并固定，当前档次代码为 mid-range |
| method_type | text | 六种判别值之一，创建后固定 |
| source_method_id | uuid? | 另存来源，禁止等于自身，保留历史标识 |
| source_revision_id | uuid? | 复制确定修订时填写，必须属于来源方法 |
| library_version | bigint | 正整数，聚合写入时递增，归档与恢复也递增 |
| created_at, updated_at | timestamptz | 创建和最后修改时间 |
| created_by, updated_by | text | 对应操作者 |
| archived_at, archived_by | timestamptz?, text? | 同为空或同有值，恢复时清空。由 archived_at 推导归档状态 |

来源方法可能从未发布且日后被物理删除。建议将 source_method_id 作为创建时校验的历史标识，单独存在时不设阻止删除的外键。source_revision_id 有值时要求 source_method_id 非空，用二者组合引用 method_revisions 的 (method_id, revision_id)。不得级联删除另存副本。

### 4.3 method_drafts

| 列 | 类型 | 规则 |
| --- | --- | --- |
| method_id | uuid | 主键兼外键，引用 methods，每个方法至多一行 |
| draft_version | bigint | 正整数，建议取本次写入递增后的 library_version，重建草稿也不复用旧值 |
| base_revision_id | uuid? | 与 method_id 一起引用本方法的底稿修订 |
| configuration | jsonb | 完整替换当前草稿，结构要求见第 2 节 |
| updated_at, updated_by | timestamptz, text | 最近一次保存时间与操作者 |

### 4.4 method_revisions

| 列 | 类型 | 规则 |
| --- | --- | --- |
| revision_id | uuid | 主键，供外部固定引用 |
| method_id | uuid | 引用 methods，禁止级联删除 |
| revision_number | integer | 从 1 递增，方法内唯一 |
| base_revision_id | uuid? | 本方法历史底稿，与 method_id 组成自引用，禁止指向本次修订 |
| name, description | text, text? | 发布时的名称与描述 |
| instrument_tier, instrument_model, method_type | text | 从方法复制的适用范围，发布时核对 |
| configuration | jsonb | 完整配置，包含处理链和格式版本 |
| revision_note | text? | 修订说明 |
| published_at, published_by | timestamptz, text | 发布时刻与发布人，发布即创建修订 |

唯一约束为 `(method_id, revision_number)` 和 `(method_id, revision_id)`。后者供复合外键使用。先建方法和修订，再补来源外键。底稿只能是已存在的较早修订。业务写入角色对修订只读和追加，禁止普通更新、删除或覆盖。修订行存在即已发布，不重复存发布标志。

### 4.5 method_favorites

| 列 | 类型 | 规则 |
| --- | --- | --- |
| issuer, subject | varchar(512) | 沿用已验证的身份签发方和主体标识 |
| method_id | uuid | 引用 methods，合法物理删除方法时级联删除收藏 |

主键 `(issuer, subject, method_id)` 支持按用户查询和去重。身份由服务端提供，不接受客户端冒用他人身份。

### 4.6 完整性与查询索引

建议沿用仓库已有的 PostgreSQL `NULLS NOT DISTINCT` 语义，根目录使用 NULL 时仍保证唯一。以下 SQL 为索引设计示意，不是可独立部署的迁移。

```sql
CREATE UNIQUE INDEX uq_folder_sibling_name
    ON methods.method_folders (parent_id, lower(btrim(name))) NULLS NOT DISTINCT;
CREATE UNIQUE INDEX uq_active_method_name
    ON methods.methods (folder_id, lower(btrim(name))) NULLS NOT DISTINCT
    WHERE archived_at IS NULL;
CREATE INDEX ix_methods_folder ON methods.methods (folder_id);
CREATE INDEX ix_active_methods_model_type
    ON methods.methods (instrument_tier, instrument_model, method_type)
    WHERE archived_at IS NULL;
CREATE INDEX ix_favorites_method ON methods.method_favorites (method_id);
```

名称写入时统一去除首尾空格并拒绝空名，大小写比较以数据库规则为准。完整目录索引覆盖已归档方法，支持空目录检查。修订唯一索引可按方法倒序读取最新修订。默认不索引整个 JSONB，按实际查询计划评估扩展。

数据库检查配置为对象、必需键存在且类型正确、schemaVersion 为受支持的正整数、两条链为数组，显式拒绝缺键和 JSON null。修订中判别值须与列一致。草稿与方法跨表的一致性由 Methods 在同一写事务中校验，不能依赖跨表 CHECK。正版本、非空名称、归档字段配对、父子非自指由行级约束兜底。

## 5. 写入事务与冲突

用户编辑期间不持有数据库锁。Server 先鉴权和解析输入，在短事务中核对目标、预期版本和状态。耗时计算、SDK 调用及文件操作均不进入方法库事务。

| 命令 | 同一事务内的关键步骤 | 冲突与失败 |
| --- | --- | --- |
| 创建、另存 | 校验来源和目标能力，写方法与首份草稿。复制草稿时核对来源版本 | 重名或来源已变化则不创建副本 |
| 保存草稿 | 对未归档方法按预期 library_version 条件更新，同时核对当前 draft_version 或预期无草稿。写入新令牌和配置 | 任一步不匹配则整体回滚。保留本地修改，允许重新加载或另存，禁止自动合并 |
| 发布 | 先按预期版本取得该方法写入权，核对确切草稿和发布权限。校验通过后取该方法最大修订号加一，插入完整修订，删除匹配草稿并更新方法版本 | 仅在同一方法写入已串行化后分配编号。删除草稿行数不为 1 或任何失败都回滚，不能留下半次发布 |
| 丢弃、覆盖 | 核验版本、用户意图和是否已有发布修订。覆盖时重新建立底稿关联 | 拒绝陈旧确认和丢弃唯一未发布方案 |
| 改名、移动、恢复 | 校验目标目录和预期版本，写入新归属或名称，由唯一索引裁决并发重名 | 冲突时保留原归属或归档状态。建议批量移动按稳定 ID 顺序核验，整批成功或回滚 |
| 移动目录 | 校验目标的祖先链。建议目录结构写入使用可串行化事务，避免并发互移成环 | 检出环或序列化冲突时拒绝，重新读取目录后再操作 |
| 物理删除 | 与发布竞争同一方法写入权，确认从未发布，删除草稿、收藏及方法。目录删除受外键保护 | 不递归删除目录，不移动或删除目录中的内容 |

例如甲乙都读取草稿 7，甲发布并从 V2 重建草稿。新草稿的令牌必须大于 7，乙的旧保存请求即使方法 ID 未变也会失败。重命名与发布并发时同样核验方法版本，防止冻结未经确认的新名称。

**请求重试。** 幂等与乐观并发解决不同问题。沿用[首发基线](00-first-release-baseline.md)对请求身份、操作、目标、规范化输入和预期版本的核验。同一请求同一语义返回原结果，同键异义拒绝。发布响应丢失后先查已提交的修订回执，不得用后来创建的草稿再次发布。回执与业务结果原子提交。五张业务表不限定技术回执的物理数量，现有创建和发布回执的等价保障必须保留，不能依赖未来的 AuditLogs 去重。

## 6. 工作流、采集与计算

1. **选择**　新绑定只允许选取未归档方法的确切已发布修订。处理步骤默认沿用对应采集修订，也可显式指定其他兼容的已发布修订。若数据来自多个方法且无法唯一确定默认来源，应要求明确选择，不能猜测。
2. **冻结**　工作流定版时保留绑定方式和解析出的修订 ID。后续重命名、发布新版本或归档不改变原绑定。新增绑定与归档并发时应在提交前复核选择资格。
3. **执行**　发布仅说明方案合法完整。受理前仍须验证当前仪器、型号、执行实现、附件、安全状态与排他控制权。批内临时调参只影响尚未扫描的行，须显式保存到方法草稿并发布才可供外部绑定。
4. **处理**　允许跨型号、跨方法类型。Server 核对实际输入的维度、坐标范围、单位、采样条件、完整性、校准和算法要求。缺少所需波长时拒绝依赖该波长的计算，不静默补值。显式选择其他处理修订不改变原采集依据。
5. **追溯**　采集和计算分别保留来源修订与实际快照。覆盖参数按[配置解析规则](02-domain-and-scientific-data.md)处理。重算创建新正式结果，恢复旧计算时不得替换其原输入、配置和算法版本。

例：用 Lambda 35 Peak 上的扫描方法 A V3 取得光谱，显式选择 Lambda 365+ 扫描定量方法 B V2 处理。若光谱覆盖和校准等条件满足，采集仍追溯到 A V3，计算追溯到 B V2 和实际算法依据。之后发布 B V3 不改变这次结果。

## 7. 实施验收清单

以下为待实现和执行的验收用例，不能作为现有通过证据。

| 范围 | 必须观察到的结果 |
| --- | --- |
| 空库与重复启动 | 新库生成五张业务表和约束，第二次启动不重复建表。旧库在首个新脚本执行前被拒绝，原数据不变 |
| 类型和配置 | 六类分别覆盖合法配置、能力缺失与非法处理步骤。拒绝 Lambda 45、错误分档和不支持的组合。旧格式可读且原修订不变 |
| 名称与目录 | 根级和普通目录并发创建同名仅一个成功。跨目录允许重名，目录与方法可同名。拒绝并发互移成环、删除含已归档方法的目录 |
| 发布与回滚 | 发布后无草稿，历史名称保持。仅改处理配置得到新修订。模拟插入后失败，旧草稿仍在且无新增修订 |
| 竞争与重试 | 双保存、双发布、删除与发布竞争、丢弃后重建均不能覆盖新值。响应丢失后同键重放只返回原结果，同键异义失败 |
| 另存与还原 | V2 作为 V6 底稿可追溯。删除未发布来源后另存副本仍独立，跨型号不带入非法配置 |
| 归档与收藏 | 归档释放名称、禁止新增绑定、原绑定仍可用。恢复重名时可改名或换目录。两个用户的收藏互不干扰 |
| 工作流与科学结果 | 默认和显式处理来源均可追溯。输入不兼容被拒，已发布但设备不支持时拒绝执行。再发布不改变既有采集和计算 |

领域测试覆盖规则，真实 PostgreSQL 集成测试覆盖外键、唯一性、事务与竞争，工作流端到端测试核对来源和快照。真实仪器、SDK、恢复及生产权限另取证，数据库测试不能替代。

## 8. 新基线与现状差异

按 [ADR-0007](../adr/0007-server-database-baseline.md) 重建整个 Server PostgreSQL 初始迁移，从 0001 编号。仅在全新隔离库验证，保留旧库、原科学文件、DeviceHost Journal 和 Spool。切换前在原环境核清未决责任。首发冻结后只追加迁移。

| 当前实现 | 实施要求 |
| --- | --- |
| 扫描命名的共享表、逐次草稿历史、仅 Scan 发布 | 统一五表，所有类型复用发布逻辑。同步调整持久化查询、工作流引用和迁移测试，不只改表名 |
| 配置内含型号、旧的 processing_revision、Lambda 45 分支 | 型号移到方法列并随发布冻结。处理配置整体版本化，调整读写契约、编辑器和测试。拒绝已移除型号 |
| 非空目录可迁出内容后递归删除 | 改为单独的批量移动和空目录删除，前后端统一冲突提示 |
| 旧领域说明采用不可变配置历史及可编辑头 | 依据 ADR-0006 改为单份可选草稿，保留 Method 聚合边界及发布、执行快照的不可变性 |
| 现有锁定、复核、批准及专用事件表 | 编辑并发不再依赖会话锁。复核与批准属于独立的业务控制，不能从草稿状态推导。实施前明确这些控制与统一审计的衔接，未确认前不得绕过现有授权、签名或审批要求 |
| 创建、发布回执及迁移脚本校验 | 保持既有幂等语义。新基线显式识别旧库，更新脚本清单、校验测试及开发指南 |

本设计不新增专用审计表，不决定未来 AuditLogs 的接口、保留期或权限规则，也不将独立重处理会话的局部编辑并入方法库。

### 实施偏差说明

| 设计建议 | 实际实现 | 原因 |
| --- | --- | --- |
| `method_folders.parent_id` | `method_folders.parent_folder_id` | 沿用现有契约与前端 API 字段名，避免无谓破坏性重命名 |
| 五张业务表 | 另保留 `method_create_receipts`、`method_publish_receipts` 两张技术回执表及 `method_heads` 视图 | 保障创建/发布重试幂等和响应丢失对账，视图投影当前草稿与最新修订 |
| 移除专用方法事件表 | 不建 `method_lifecycle_events` 表，保留 `methods.approvals jsonb` 列与 `method_approvals` 视图 | 保留现有锁定/复核/批准电子签名控制与既有接口语义，待未来 AuditLogs 统一收口 |
| 跨型号/跨类型另存 | 后端 `PostgresMethodCopy` 放开普通 `SaveAs` 跨型号/跨类型并重新校验目标能力；前端 `SaveMethodCopyDialog` 支持跨型号切换并显式列出调整项 | 禁止静默丢弃不兼容配置，同时保留同型号受控制备/手工停用副本的精确校验 |
| 工作流处理来源绑定 | `processing.scientific` 支持 `sourceMode: "default"`（跟随上游唯一采集修订）或 `"explicit"`（显式兼容已发布修订），冻结 `MethodBinding` 并传递至计算快照 `MethodSource` | 保持既有内联公式兼容，支持跨型号/跨类型处理与归档引用保护 |
