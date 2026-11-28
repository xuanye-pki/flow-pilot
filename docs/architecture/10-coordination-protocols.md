# 跨上下文控制、提交与可靠交接

同一 PostgreSQL 事务可协调多个业务所有者。独立 Host、文件、打印和签名需要跨资源协议。每项协议说明谁作决定、稳定身份是什么、发生不确定结果时谁保留责任。

## 首发适用方式

[首发实施基线](00-first-release-baseline.md)维护具体事务仲裁和机制替代关系。CP-01 的固定委托使用同库事务建立关联，CP-03/05 使用共同输入锁及完整输出清单，CP-02/04/07/08 的外部故障保证继续保留。CP-06 首发通过正式内容仅追加满足必要保留，保护与删除互斥的执行协议在开放删除前另验。

下文的跨资源父子许可、ControlBarrier、BudgetGrant、Claim/Fence 握手及动态成员 Seal 是扩展参考，不是首发必建组件。保留稳定身份、普通受理与暂停仲裁、原责任可恢复等语义。首发无自动接管或通用 Unknown 强制结算。仪器历史 `Unknown` 后恢复新独立扫描的窄范围规则见 [首发实施基线](00-first-release-baseline.md#单实例推进与恢复)。

## 八项一致性协议

| CP | 协调边界 | 强制正确性 |
| --- | --- | --- |
| CP-01 Delegation | Workflow ↔ Measurement / Processing / Reporting | 稳定委托、单一专业调度、父子控制、无假零责任 |
| CP-02 Physical Execution | Measurement ↔ Instrument/DeviceHost | 原操作 Intent/Admission/Armed/Receipt、安全与结果知识分离 |
| CP-03 Input Resolution | Activity Owner ↔ Sample/Method/Data | 显式解析、实际版本冻结、数据保护与有效性复核 |
| CP-04 Scientific Commit | Measurement/Processing/Reporting ↔ ScientificData | 先可靠数据后正式内容引用；真实物理发生事实可先独立记录 |
| CP-05 Output Promotion | Output Owner ↔ Dependency Owners | 完整 Manifest、真实依赖版本与合法 CAS |
| CP-06 Reference Protection | Reference Owner ↔ ScientificData | 保护先行；保护与删除认领可靠互斥；提交未知不释放 |
| CP-07 Evidence Freeze | Reporting/ScientificData/Security/证据源 | 报告与必要证据闭包真实冻结、保留与可读 |
| CP-08 Signed Operation | Business Owner ↔ Product Security | 实际内容与修订绑定；签署事实及业务 CAS 分别核对 |

## 父子受理、控制与结算

### 父子委托

```mermaid
sequenceDiagram
 participant P as Parent NodeExecution
 participant C as Child Domain
 participant Q as Wake/Dispatcher
 P->>P: Commit stable DelegationIntent + pending responsibility
 P->>C: Prepare / find original DelegationId
 C->>P: Coordinate parent admission permission
 P-->>C: Fenced control/budget decision
 C->>C: Idempotent Child Admission
 C-->>P: ChildId + acceptance evidence
 P->>P: Persist child link + WaitId
 C->>C: Execute / settle professional child
 C-->>Q: Signal (rebuildable if fact queryable)
 Q->>P: Wake original delegation
 P->>C: Query real ChildSettlement and manifest
 P->>P: Validate protected output / settle parent
```

**安全约束：** Parent Pause 与 Child Admission 不能只依赖最后一次 `GetParentStatus`。首发共同锁定父控制记录，核验控制与创建子活动关联同事务提交；Arm 再经相同门禁。Child 已开始则保留其实际安全责任。上图描述的分阶段许可/屏障协议用于未来跨资源委托，不要求首发拆成多阶段交接。

| 边界 | 约束 |
| ---------------------------------------- | --------------------------------------------------------- |
| Parent → child delegation | 原稳定委托；父控制与子受理原子协调；不重复创建专业执行；实际 child 结算或合法既有交接成立后才能注销对应责任 |
| Activation → node | 消费实际激活与建立执行责任原子或可恢复交接，不能因为瞬时责任数为零而提前结算 |
| Member admission → Seal | 实际准入与封闭共享门禁；封闭后的实际成员集不可 reopen；Barrier 核对全部真实已准入责任 |
| Actual occurrence → data materialization | 发生事实、内容可靠提交各自成立；已知动作无数据仍真实发生 |
| Formal data → professional settlement | 只有在必要输出、实际受理及保护满足时才正式成功；真实部分与失败诊断可按事实保留 |
| Professional settlement → current output | 完整 OutputManifest、实际权威依赖、必要保护及合法提交资格原子协调；拒绝提升不撤销专业事实 |
| Evidence → signature/business commit | 固定实际必要证据及保护；签署事实与业务提交分别结算；不继承至新内容 |

CP-02 主要规范真实仪器安全；DeliveryOperation、DeletionClaim 仅复用外部副作用原则，不移入 Instrument。CP-04 的“先可靠数据，再正式数据引用”不限制先记录真实物理发生事实。保留普通成功所需的全部实际必要输出与责任闭合；如需对必要未知操作进行异常父级非成功终止，须另行批准例外处置规则。

所有局部事务目录（SC/SD/PR/LC/RT/DL/BS-TX 等）说明逻辑事务边界，按已有 CP 共用可靠机制及跨域协调。优先统一关系型事务资源；不得为每个目录额外创建通用协调平台，也不得强制跨域共享可写聚合。

## 事务边界及恢复矩阵

### 事务矩阵

| 边界 | 推荐实现语义 | 未能证明时 |
| --- | --- | --- |
| Activation 消费 → NodeExecution | 同事务或明确可靠责任交接 | 禁止假零 Root/Scope 结算 |
| Claim → Domain Admission（扩展） | 首发无通用 Claim；未来引入时重新确定同事务或 Reserve/Activate/Confirm 握手 | 不能用技术认领替代专业受理 |
| Parent Pause → Child Admission | 同资源事务或跨资源 Fenced Permit + Durable Barrier | 禁止旧许可启动新物理动作 |
| Member Admission ↔ Seal | 相同领域权威的一致性门禁 | 不得封闭后新增已准入成员 |
| Instrument Intent/Admission/Armed → SDK | 前置持久化，SDK 事务外；Host Journal/Spool | Armed Unknown 不重放 |
| Artifact Payload → Commit | 长数据写入/校验在事务外；CommitOperationId 短事务 | 按原提交身份核对 |
| CalculationSettlement → Parent | Child 专业结算与 Parent 消费分开 | 不伪造父节点成功 |
| Dynamic Dependency → Output CAS | 在正式提交点保证权威依赖版本有效与 Manifest 完整 | 无法证明则拒绝 Current Promotion |
| Protection ↔ DeletionClaim | 保护与回收认领可靠互斥，真实引用提交核对 | Unknown 不解除保护、不危险删除 |
| Domain Commit → Required Event | 与必要 Outbox 同本地事务；消费者 Inbox 幂等 | 不以可丢失 Signal 承载唯一事实 |
| ES Signature → Business Commit | 签名与业务状态分别持久化和核对 | 原签名不移植到新修订 |

### 反例：计算检查过修订，仍可能发布过期浓度

假定样品行修订 5 的稀释倍数为 2，计算 C5 已按这一数值完成。测量任务的结果槽当前版本为 8。以下是检验 CP-03 与 CP-05 的一组示例值。

| 顺序 | 输入所有者与计算活动 | 输出所有者 |
| --- | --- | --- |
| 1 | C5 冻结行修订 5、曲线与原谱，得到可追溯的浓度结果 | 准备向版本 8 的槽提交完整 Manifest |
| 2 | 一次普通读仍看到行修订 5 | 在事务外检查依赖，通过 |
| 3 | 操作员将稀释倍数改为 3，行修订变为 6 | 槽本身仍是版本 8 |
| 4 | C5 是基于修订 5 的合法计算事实 | 仅比较槽版本的 CAS 可以成功，却会让照旧参数算出的浓度成为当前值 |

正确的提交要协调**实际依赖版本与整个输出清单**。统一 PostgreSQL 资源可在满足隔离条件的同一事务中核验依赖并更新槽；各模块仍通过所有者契约参与。跨资源实现要给出对实际修改者也有效的等价屏障。若修订 6 先提交，C5 留作历史，拒绝其提升。若 C5 合法先发布，后续修订使动态输出失效，正式消费时须重新检查。异步 Stale 通知可以迟到，已冻结的历史报告仍引用原证据。FT-20 要分别验证这两种顺序。

### 反例：查询不到引用，保护仍不能释放

报告生成者已取得谱 A 的保护凭据；正式引用的提交应答丢失。恢复进程暂时查不到引用并按超时解除保护，随后 GC 认领删除，先前挂起的提交却仍可能成功。这样会得到一个合法登记、内容已被删掉的报告引用。

CP-06 要求恢复方按原提交身份查询，并在清理前确认两个条件：正式引用确实没有建立，旧提交者也已失去建立该引用的资格。结果未知期间保留保护；保护与删除认领竞争时由同一门禁仲裁。CP-07 再将正式报告所需的非 Artifact 证据交给各自所有者冻结保存。FT-19 在开放删除后检查此窗口；首发正式内容仅追加，但临时文件清理同样必须关闭提交资格并排除迟到提交。

### 典型崩溃/冲突恢复

| 故障 | 必要恢复 | 禁止捷径 |
| --- | --- | --- |
| Work Queue/Signal 丢失 | Domain Pull + Scanner 找回原责任 | 再造新 Node |
| Claim/Dispatch ACK 丢失 | 原 ClaimId/Fence/DomainEffectiveFence 对账 | 让旧 Worker 继续提交 |
| Wait 响应先到或 ACK 丢失 | 真正事实源、WaitId/Correlation 重查 | 内存回调作为唯一记录 |
| Parent Intent、Child 接受间崩溃 | DelegationId 贯穿父子对账 | 重新创建 Child |
| Pause 与 Child Admission 并发 | 正式权威 Permit、Barrier 和专业受理排序 | 异步 Running 缓存放行 |
| Host SDK 调用窗口崩溃 | 原 OperationId、Host Journal、实际设备知识 | Idle/Timeout 推断 NotExecuted |
| Host 接管 | 排除旧物理访问、核对当前安全、原操作与 Stop | 只凭新 HostSession 开启扫描 |
| Spool 数据块重复或同键异内容 | 内容校验、冲突隔离与可靠确认 | 覆盖不同真实内容 |
| Artifact 已提交、ACK 丢失 | 原 CommitOperationId 查询 | 新 Artifact 假幂等 |
| 当前依赖变化、Output CAS 竞争 | 权威依赖版本/保护/完整 Manifest 同步核验 | 远端读 revision 后本地盲 CAS |
| 保护成功、引用提交未知 | 查原引用/ProtectionId、维持保护 | TTL 清理保护 |
| Server 恢复旧备份 | 权威代次防复用和可信 Host/数据对账 | 复活旧授权/释放占用 |

## 长期未知的例外处置：候选，未批准

候选方案希望改善长期 Unknown 的业务活性，同时保持四个独立维度：历史 OutcomeKnowledge、当前实际安全、旧执行隔离、剩余责任处置。当前无可行进一步观察路径不代表历史事实永远不可取得。ExceptionalDisposition 是候选的独立处置记录（非 AR），拟冻结实际恢复评估、隔离依据、剩余责任清单、接收方、授权及处置结算，不改变真实 OperationSettlement。

| 操作 | 候选剩余责任接收者 | 必须继续维持的限制 |
| ------------------------- | ------------------------------------------------------ | ------------------------------ |
| InstrumentOperation | InstrumentRuntime/InstrumentOperation、Measurement/Data | 实际设备安全、迟到命令、原采集证据；父结算不能自动使设备可用 |
| DeliveryOperation | Reporting 原交付责任 | 保持实际目标及外部记录冲突限制；新 ID 不消除重复风险 |
| DeletionClaim | Scientific Data 生命周期与物理存储责任 | 原危险目标禁止复用；未知不能宣称完整擦除 |
| Signed Business Operation | 原业务所有者与既有 ES | 原签署与业务提交分别核对、保护原签署依据 |

候选流程：关闭 ordinary admission → 固定恢复评估及实际冲突范围 → 核验隔离 → 枚举未决责任 → 接收方可靠承接 → 授权异常处置并提交 → 具备条件的父级非成功结算。接收者不改变原专业事实写入权威；权威责任不得出现空窗。Operational Unknown 保留，必要科学输出及真实交付/签署条件不能被异常交接假造满足。后续合法迟到证据追加真实认知，不自动打开已终止父执行或提升原输出。行政风险接受不替代实际安全证明。

即使以后批准剩余责任移交，也必须保留原历史知识、迟到证据及恢复限制。当前不能强制释放或结算。

## 工程实现待证明的问题

1. **谁在同一事务中核验 Domain Fence 与受保护业务提交？** 若不同事务资源，具体何时旧 Fence 失效、新 Fence 生效？
2. **父级 Pause 的线性化点如何阻止迟到 Child Admission？** 已发放未确认许可如何追踪、撤销和核对？
3. **如何证明同一 PhysicalResourceKey 的旧 SDK 进程无法发新命令？** 设备真实支持什么排他手段？
4. **Host Armed 后 ACK 丢失、Journal/Spool 恢复时如何关联原 OperationId 与数据完整性？** R0～R4 能力按动作如何验证？
5. **动态依赖变更与 Output Promotion 的提交顺序如何证明？** 不能只远端读取版本再做本地 CAS。
6. **保护与危险删除的共同门禁由谁实现？** 数据库恢复旧备份时，如何确保旧身份/授权不复活？

以上问题按能力适用：1 的通用 Fence 握手和 6 的危险删除互斥后移，2 首发以共同控制行锁证明；3～5 及旧备份还原仍须验证。未得到测试或可验证协议证明前，不应宣称对应生产路径已经具备完整安全保证。
