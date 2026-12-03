# Flow Pilot 文档

从首发实施基线开始，再按当前任务查阅专题。架构文档记录设计与验收要求。[项目 README](../README.md)介绍项目与当前能力，[开发指南](development.md)提供本地启动与验证命令。

工作流优先的实施顺序、红酒 POC 和后续切片安排见 [MVP 实现路线图](mvp-roadmap.md)。

前端工作台的产品交互与状态语义见[前端工作台设计](frontend-workbench-design.md)，视觉 Token 和组件呈现见[前端设计系统](../web/flow-pilot-web/DESIGN.md)，当前功能入口和验收场景见[前端工作台迁移](frontend-workbench-migration.md)。

## 目录用途

```text
docs/
├── README.md                       # 文档入口
├── development.md                  # 开发环境、启动与验证
├── mvp-roadmap.md                  # MVP 实施顺序与阶段退出条件
├── frontend-workbench-design.md     # 工作台交互、导航与状态语义
├── frontend-workbench-migration.md  # 工作台切片、迁移范围与验收
├── agents/                         # 工程技能配置
├── architecture/                   # 首发基线与架构专题
│   ├── figures/                    # 正文引用的 SVG 插图
│   └── diagrams/                   # 可编辑的 draw.io 源图
├── concepts/                       # 产品概念说明
├── verification/                   # 切片手动验证步骤与验收记录模板
└── references/
    └── wine-analysis/              # 葡萄酒分析参考资料
```

## 推荐阅读顺序

1. [首发实施基线](architecture/00-first-release-baseline.md)：首发范围、机制选择、事务边界与恢复要求。
2. [系统与模块架构](architecture/01-system-and-modules.md)：业务所有权、程序装配与模块协作。
3. [验证、部署与发布架构](architecture/04-verification-and-release.md)：S0–S6 切片、验收门禁与启用证据。
4. 按下表进入当前任务相关的专题。专题中的扩展方案不自动成为首发前置要求。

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

## 概念说明与图源

- [UV-Vis 可配置工作流图解](concepts/uvvis_workflow_explained_visual.html)：产品概念和操作场景说明，不代表功能已实现或客户场景已验证。
- [业务架构 draw.io 源图](architecture/diagrams/uvvis_business_architechture_diagram.drawio)：可编辑的业务架构参考图；首发实施范围以架构基线为准。

## 手动验证与验收

- [S1 手动验证与验收指引](verification/s1-manual-acceptance.md)：独立采集、部分谱、断连与重启恢复，以及目标存储和 Windows 平台门禁；包含证据记录模板。

## 外部参考资料

- [葡萄酒分析应用资料（英文）](<references/wine-analysis/Wine Analysis using the LAMBDA 365+ Touch UV_Vis Spectrophotometer-1.pdf>)
- [葡萄酒分析应用资料（中文译本）](<references/wine-analysis/LAMBDA 365+ Touch 葡萄酒分析（中文版）.pdf>)

## 工程技能配置

- [Issue tracker](agents/issue-tracker.md)：GitHub Issues 工作流。
- [Triage labels](agents/triage-labels.md)：五个默认标签及含义。
- [Domain docs](agents/domain.md)：领域词汇与 ADR 的读取、创建约定。
