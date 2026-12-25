# Flow Pilot 文档

先读 [MVP 目标与范围报告](product/mvp-goals-and-scope.md) 确认交付范围和实施检查点，再用 [MVP 快速检查表](product/mvp-quick-checklist.md) 登记验收证据。

[项目 README](../README.md)介绍工作站，[开发指南](development.md)提供本地启动与验证命令。

前端交互与状态语义见[前端工作台架构](architecture/13-frontend-workbench.md)，视觉 Token 和组件呈现见[前端设计系统](../web/flow-pilot-web/DESIGN.md)，候选验收场景见[验证与发布](architecture/04-verification-and-release.md#前端候选验收场景)。

## 目录用途

```text
docs/
├── README.md                       # 文档入口
├── development.md                  # 开发环境、启动与验证
├── product/                        # MVP 范围、交付检查点与验收检查表
├── agents/                         # 工程技能配置
├── adr/                            # 架构决策记录（ADR）
├── architecture/                   # DP-01 实施基线、发布验证与架构专题
│   ├── figures/                    # 正文引用的 SVG 插图
│   └── diagrams/                   # 可编辑的 draw.io 源图
├── plan/                           # 阶段性重构与实施计划
├── concepts/                       # 产品概念说明
└── references/
    └── wine-analysis/              # 葡萄酒分析参考资料
```

## 推荐阅读顺序

1. 阅读 [MVP 目标与范围报告](product/mvp-goals-and-scope.md) 和 [MVP 快速检查表](product/mvp-quick-checklist.md)。
2. 在 [验证、部署与发布架构](architecture/04-verification-and-release.md) 查找故障断言和路径启用证据。
3. 按任务查阅 [DP-01 实施基线](architecture/00-first-release-baseline.md)、[系统与模块架构](architecture/01-system-and-modules.md) 及下列专题。DP-01 的切片编号用于追溯对应实施与验收记录。

## 架构专题

| 任务 | 文档 |
| --- | --- |
| 领域边界与科学数据模型 | [02 领域与科学数据架构](architecture/02-domain-and-scientific-data.md) |
| 执行、调度与设备集成 | [03 执行、运行时与设备架构](architecture/03-execution-runtime-and-devices.md) |
| 工作流定义与测量责任 | [05 工作流定义、测量任务与运行责任](architecture/05-workflow-and-measurement.md) |
| 正式计算、重处理与定量 | [06 科学处理、重处理与定量](architecture/06-scientific-processing.md) |
| 仪器控制与安全恢复 | [07 仪器权威与 Trusted DeviceHost](architecture/07-trusted-devicehost.md) |
| 科学内容提交与保留 | [08 科学数据提交、保护与生命周期](architecture/08-artifact-lifecycle.md) |
| 报告、交付与既有安全系统 | [09 报告、交付与产品安全](architecture/09-reporting-and-delivery.md) |
| 跨模块控制与可靠交接 | [10 跨上下文控制、提交与可靠交接](architecture/10-coordination-protocols.md) |
| 查找设计决策 | [11 架构决策目录](architecture/11-decision-catalog.md) |
| 查找稳定规则编号 | [12 领域与执行不变量](architecture/12-invariants.md) |
| 前端文档、命令与状态所有权 | [13 前端工作台架构](architecture/13-frontend-workbench.md) |
| 方法库、版本与数据库设计 | [14 方法库领域模型与数据库设计](architecture/14-method-library.md) |

## 架构决策记录（ADR）

| 编号 | 决策 |
| --- | --- |
| ADR-0001 | [共享 Phoenix 协议层并重新设计双形态、全兼容仪器模拟器](adr/0001-phoenix-protocol-and-simulator-architecture.md) |
| ADR-0002 | [Server 与 DeviceHost 最小 IPC、调用前日志与原谱交接契约](adr/0002-server-devicehost-ipc-journal-and-handoff.md) |
| ADR-0003 | [单工作站运行平台、启动单实例锁与恢复门禁](adr/0003-single-instance-exclusivity-and-runtime-platform.md) |
| ADR-0004 | [S0 真机能力核验结论与 S1 DeviceHost 契约约束](adr/0004-s0-real-hardware-verification-lambda35-peak.md) |
| ADR-0005 | [S1 模块适配边界、PostgreSQL 数据栈与受管 `.sp` 原谱持久化方案](adr/0005-s1-module-boundaries-persistence-and-sp-storage.md) |
| ADR-0006 | [方法按完整测量方案发布](adr/0006-method-configuration-and-publication.md) |
| ADR-0007 | [首次正式发布前重建 Server 数据库基线](adr/0007-server-database-baseline.md) |

## 概念说明与图源

- [UV-Vis 可配置工作流图解](concepts/uvvis_workflow_explained_visual.html)：产品概念和操作场景说明，不代表功能已实现或客户场景已验证。
- [业务架构 draw.io 源图](architecture/diagrams/uvvis_business_architechture_diagram.drawio)提供可编辑的架构参考。

## 手动验证与验收

- [MVP 故障验证](architecture/04-verification-and-release.md#mvp-故障验证)列出适用性判断和新增场景的故障断言。
- [DP-01 独立采集现场门禁](architecture/04-verification-and-release.md#dp-01-独立采集现场门禁)收录独立采集、部分谱、断连与重启恢复的实测要求。

## 外部参考资料

- [葡萄酒分析应用资料（英文）](<references/wine-analysis/Wine Analysis using the LAMBDA 365+ Touch UV_Vis Spectrophotometer-1.pdf>)
- [葡萄酒分析应用资料（中文译本）](<references/wine-analysis/LAMBDA 365+ Touch 葡萄酒分析（中文版）.pdf>)

## 工程技能配置

- [Issue tracker](agents/issue-tracker.md)：GitHub Issues 工作流。
- [Triage labels](agents/triage-labels.md)：五个默认标签及含义。
- [Domain docs](agents/domain.md)：领域词汇与 ADR 的读取、创建约定。
