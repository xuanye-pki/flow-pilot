---
title: Flow Pilot — MVP 快速检查表
version: '1.0'
status: Active
language: zh-CN
companion: mvp-goals-and-scope.md
---

# Flow Pilot — MVP 快速检查表 V1.0

> 配套报告为 [MVP 目标与范围报告](mvp-goals-and-scope.md)。
>
> 用于范围确认、阶段评审和发布验收。未勾选表示此处尚未登记验收证据。

## 0. 使用规则

- `[x]` 仅表示对应验收条件已通过并有可追溯证据，不表示仅完成设计或代码。
- Must 不通过则不能宣布完整 MVP 交付；Conditional 必须确认适用性，未启用则记录禁用依据。
- 安全门禁随真实路径同步完成，不得以 Mock 通过替代真实设备、科学及生产验收。
- 业务场景和发布门禁见配套报告，FT-01～26 的断言和适用性见 [MVP 故障验证](../architecture/04-verification-and-release.md#mvp-故障验证)。

| 评审信息 | 填写 |
|---|---|
| Release / Build | |
| 验收环境 / 仪器 / SDK | |
| 产品模式（STD / ES 等） | |
| 评审人 / 日期 | |
| 测试证据索引 / 缺陷清单 | |
| 发布决定 | Pending |

## 1. 范围确认

- [ ] 单工作站、Standalone、单台真实 UV-Vis 仪器；人工制样。
- [ ] 四个核心业务场景 SC-A～SC-D 确认为 Must。
- [ ] 首批约 12 种节点语义及有界纠正表达方式确认。
- [ ] 首批光谱处理、校准定量、统计、QC 算法及 Golden Dataset 确认。
- [ ] 独立 Task、重处理、一种受控导入格式、基本报告纳入范围。
- [ ] 工作台职责、首版报告格式及产品模式/ES 适用性确认。
- [ ] 后续增强、非目标及范围变更机制确认。

## 2. 核心业务场景（SC）

### SC-A — 常规批量样品分析

- [ ] SC-A01：动态样品表；输入可编辑、正式输出只读。
- [ ] SC-A02：ForEach 实际准入、封闭及结算正确。
- [ ] SC-A03：仪器准备 → 真实测量 → 光谱处理 → 定量闭环。
- [ ] SC-A04：统计观察单位明确，QC Fail 与技术失败分离；Unknown/Error 不默认通过，也不进入普通默认路径。
- [ ] SC-A05：Pass 生成冻结输入的报告，Fail 进入明确处置或有界纠正。

### SC-B — 样品派生、多方法、多源计算

- [ ] SC-B01：S0 → S1/S2 真实派生，独立 SampleId 及谱系。
- [ ] SC-B02：分别使用 M1/M2，实际 Acquisition 与 MethodSnapshot 独立。
- [ ] SC-B03：逻辑并行、单台仪器物理排他。
- [ ] SC-B04：Join 按真实成员汇聚，显式 Binding，冻结实际输入。
- [ ] SC-B05：配置化多源计算合法，最终结果反向追溯原始 Sample 与两次采集。

### SC-C — 方法开发与重处理

- [ ] SC-C01：独立 Task 不依赖 WorkflowInstance。
- [ ] SC-C02：测量参数修改仅作用于后续合法采集。
- [ ] SC-C03：预览不改变正式输出或触发正式副作用。
- [ ] SC-C04：一次采集多次正式计算，独立配置快照/Artifact，不重扫、不覆盖事实。
- [ ] SC-C05：Current CAS 正确；固定历史引用不变；终态重处理采用独立 ReprocessingSession。
- [ ] SC-C06：历史/导入数据合法参与计算，不伪造 Acquisition。

### SC-D — 动态分析与异常恢复

- [ ] SC-D01：PauseRequested 与 Paused 分离；真实静止屏障成立。
- [ ] SC-D02：合法增样/排除/调整配置，已发布拓扑和实际事实不变。
- [ ] SC-D03：恢复原身份、重新核验资格；Admission/Seal 竞争安全。
- [ ] SC-D04：重启、重复派发、人工等待及迟到回执可恢复原责任。
- [ ] SC-D05：Unknown 核对原操作，部分数据保留，不盲重扫或无依据释放。

## 3. Must 功能覆盖（按 BC 快速核查）

- [ ] WF：Designer、节点配置/绑定、验证/发布/版本、顺序/分支/ForEach/Parallel/Join、有界纠正、人工等待、控制/监控、可信扩展。
- [ ] SP：Sample、SampleTable、动态三类字段、人工制样/谱系、Replicates/Measurements、分组、增样/排除、实例局部隔离。
- [ ] MT：方法编辑/发布、测量/处理参数、动态绑定、样品级覆盖、专业实际快照。
- [ ] MI：独立 Task/委托、真实设备连接/准备/独占/采集/实时显示、完整性/保存、安全停止及 Unknown 核对。
- [ ] PR：可信 Processor、ExpressionEngine、类型/单位、基础算法、多源 Pipeline、校准定量、Mean/SD/RSD、QC、预览/重处理、依赖失效。
- [ ] SD：统一 Spectrum、不可变 Artifact、结构化结果、历史引用/受控导入、来源/依赖/Current、数据保护、基础备份恢复。
- [ ] RS：权限/Audit Trail、基本模板/报告生成/历史查看/冻结、本地文件导出、审核/发布、ES 接口适配与验证。

### 首批节点语义

- [ ] 控制：Start、End、Condition、ForEach、Parallel、Join；有界纠正语义已落实。
- [ ] 专业：HumanTask、SamplePreparation、Measurement、Calculation、Evaluation/QC、Report。
- [ ] 新算法通过 Processor/配置扩展，不为每个算法新增 Runtime 状态机。

## 4. 前端工作台

[前端候选验收场景](../architecture/04-verification-and-release.md#前端候选验收场景)按切片记录实际证据。

- [ ] UI-01～03：Home 基础入口、Workflow Designer、Workflow Monitor。
- [ ] UI-04～06：Measurement、Method Editor、Sample Table。
- [ ] UI-07～10：Scientific Analysis、Data Explorer、Report Viewer、Instrument。
- [ ] 单组 Tabs、Document Session 隔离、Open or Activate、Dirty Guard、上下文命令、基础布局恢复。
- [ ] MUI / AG Grid Community / 专业组件组合，品牌色及既定 UI 基线落实。
- [ ] 正交状态、Unknown、Partial、QC、Stale、连接新鲜度及恢复入口正确呈现。
- [ ] 关闭 Tab 不取消任务，重连不重发真实命令，保存/发布/执行/正式提交分离。

## 5. 架构与正确性门禁

### Architecture MVP

- [ ] AR-01：8 BC 各自 Assembly；无跨 BC 直接 ProjectReference；公开契约、Adapter、依赖治理通过。
- [ ] AR-02：Standalone / Browser First / 独立 DeviceHost；物理排他、Journal、Spool。
- [ ] AR-03：固定 Revision/Plan，可信节点/算法/适配器注册与版本记录。
- [ ] AR-04：Domain Pull / Ledger / Signal / Wait / Recovery；有界 Worker。
- [ ] AR-05：Claim/Lease/Fence、专业 Admission、ControlEpoch、预算及设备占用。
- [ ] AR-06：单一 Owner、稳定委托、短事务、必要 Outbox/Inbox 及原操作恢复。
- [ ] AR-07：冻结输入、不可变 Artifact、完整 Manifest、保护、权威依赖校验及 CAS。
- [ ] AR-08：Workflow、独立 Task、重处理共享专业能力，无中央万能业务调度者。

### Release Gate

| 门禁 | 检查 | 验收证据 / 状态 |
|---|---|---|
| G-01 | [ ] 持久化责任、等待、唤醒、委托、幂等恢复 | |
| G-02 | [ ] 有效 Claim/Fence 与专业 Admission，旧写入拒绝 | |
| G-03 | [ ] 真实设备安全、排他、Unknown、迟到回执与备份对账 | |
| G-04 | [ ] 可靠数据、部分数据、Commit、完整性及保护 | |
| G-05 | [ ] 实际依赖/完整 Manifest/CAS，过期输出不可提升 | |
| G-06 | [ ] 集合 Seal、预算、Pause/Cancel 与责任保留 | |
| G-07 | [ ] Golden Dataset、科学类型/单位/容差及资源控制 | |
| G-08 | [ ] 正式报告冻结、交付核对，不盲目重发 | |
| G-09 | [ ] ES 适用性已确认；适用时签署/版本/证据/CAS 均通过 | |
| G-10 | [ ] 权限、审计、状态新鲜度、备份恢复、运维/异常入口 | |

- [ ] [FT-01～26](../architecture/04-verification-and-release.md#mvp-故障验证) 已逐项登记 Pass/Fail/N/A，适用项有通过证据，N/A 有适用性依据。
- [ ] 未启用 Conditional 功能已记录禁用依据，不能被误调用或伪装为已实现。
- [ ] ADR-108 未接受时不开放 ForceRelease / ForcedSettlement；未知责任持续受保护。
- [ ] 未验证物理删除隔离时禁用自动 GC 与危险删除。

## 6. 实施阶段检查点

本节使用产品 MVP 的切片编号。复用 DP-01 证据时记录原编号、环境和实际通过的断言。

- [ ] S0：SDK、算法、存储、安全及模板能力与风险核验。
- [ ] S1：Runtime Kernel 的持久化、认领、等待与恢复通过。
- [ ] S2：独立真实采集、安全设备操作及数据可靠落地通过。
- [ ] S3：正式科学计算、Golden Dataset 及恢复通过。
- [ ] M1 — Scientific Core：安全真实采集及计算纵向闭环。
- [ ] S4：固定拓扑、节点/作用域、分支/并行/Join、委托与输出提交通过。
- [ ] S5：样品派生、多方法、集合、导入、动态分析组合通过。
- [ ] M2 — Workflow Product：四个场景的核心编排行为通过；正式报告及适用签署验收归 M3。
- [ ] S6：报告、证据、安全集成、交付、容量及生产验证通过。
- [ ] M3 — Production MVP：四个完整场景与所有发布门禁通过。

## 7. 阻塞项处理

- [ ] BL-01：Sample 原始聚合与 ADR-107 目录冲突已裁决。
- [ ] BL-02：真实 SDK 安全能力与限制已验证。
- [ ] BL-03：复用算法及 Golden Dataset、容差已验证。
- [ ] BL-04：事务、锁、CAS、保护及持久化设计已落实。
- [ ] BL-05：DeviceHost Journal / Spool / Fence / 恢复已验证。
- [ ] BL-06：ExpressionEngine 类型/单位/四值语义已验证。
- [ ] BL-07：模板、安全接口、报告及首版 ES 模式已确定。
- [ ] BL-08：ADR-108 的禁用限制或后续明确授权已登记；不要求为发布而接受该 ADR。
- [ ] BL-09：首版仪器型号、算法、导入和报告格式、节点契约、UI 职责及重处理边界已明确。
- [ ] BL-10：V0.4 与实际 MVP 路径相关的领域及一致性冲突已处置，阶段冻结状态明确。

## 8. 最终 Definition of Done（19 项）

### 业务能力

- [ ] DOD-01：可视化定义、验证、发布、运行不同工作流。
- [ ] DOD-02：真实样品派生、多方法测量、结果组合。
- [ ] DOD-03：独立 Task、一次采集多次计算、历史重处理。
- [ ] DOD-04：动态批次、人工活动、QC、基本报告。

### 架构能力

- [ ] DOD-05：扩展可信算法无须修改 Runtime。
- [ ] DOD-06：在既有契约能力范围内扩展可信节点无须修改 Runtime 核心状态机。
- [ ] DOD-07：8 BC 业务权威、Assembly 及契约依赖验证通过。
- [ ] DOD-08：工作流与独立任务共享测量及科学计算能力。

### 正确性与安全

- [ ] DOD-09：Server / DeviceHost 重启后可恢复原执行责任。
- [ ] DOD-10：未知设备操作不盲重扫。
- [ ] DOD-11：重复请求、派发不产生非法重复事实。
- [ ] DOD-12：并发输入更新与输出提交不发布错误 Current。
- [ ] DOD-13：已发生采集及计算事实不因取消或失败丢失。
- [ ] DOD-14：结果、配置、数据来源及正式证据可追溯。
- [ ] DOD-15：所有已启用路径通过适用故障注入与科学验证。

### 产品可用性

- [ ] DOD-16：专业工作台在单工作站独立运行。
- [ ] DOD-17：真实测量、流程设计和执行监控可通过 UI 完成。
- [ ] DOD-18：数据持久化、查询、报告和基本备份恢复。
- [ ] DOD-19：权限、审计、异常提示及恢复操作入口。

## 9. 范围防膨胀与发布决议

- [ ] 未将通用 BPM、完整 LIMS、全量旧系统替代、分布式平台、任意低代码/插件平台、高级 GC/归档、完整多窗口框架或监管认证纳入 MVP（NG-01～08）。
- [ ] 所有 Must、四个场景、19 项 DOD 和适用 Gate 均通过；未启用路径和延期项有明确记录。
- [ ] 验收证据、剩余风险及发布限制经评审确认。

**发布决定：** ☐ Go　☐ No-Go　☐ Pending（需补证据或重新确认范围）

| 遗留问题 / 例外 | 影响及限制 | 负责人 | 证据 / 复验 |
|---|---|---|---|
| | | | |

> 检查编号与配套报告一致。故障注入、UI 和领域不变量的验证结果随构建登记实际证据。
