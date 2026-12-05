# Flow Pilot Web

Flow Pilot 的浏览器端紫外可见（UV/Vis）分光光度计工作台。当前提供仪器管理、实时独立测量、状态与恢复、采集历史和原始光谱下载。前端通过 Server 的应用 API 发起请求和读取状态。Server 负责业务受理与正式结果，DeviceHost 独占仪器 SDK。

## 技术选型

| 用途 | 项目依赖及职责 |
| --- | --- |
| 应用与构建 | React、TypeScript、Vite。开发环境使用 Node.js 24 和 pnpm。 |
| 界面与布局 | MUI Material 与 Emotion 提供组件和主题，React Resizable Panels 用于可调整的工作区布局。 |
| 科学数据展示 | AG Grid Community 用于数据表，ECharts 用于光谱绘图。 |
| 状态与数据 | TanStack Query 用于服务端查询和缓存，Zustand 用于应用和文档的客户端状态。 |
| Server 通信 | HTTP 请求业务操作和读取权威快照，SignalR 接收采集预览和状态更新。 |
| 自动化测试 | Vitest、Testing Library 和 jsdom 用于单元和组件测试。 |

依赖范围与实际解析版本见 [package.json](package.json) 和 [pnpm-lock.yaml](pnpm-lock.yaml)。

后续随功能切片验证 React Flow（工作流画布）、React Router（路由）、React Hook Form 与 Zod（表单）、OpenAPI 类型生成、i18next（国际化）和 Playwright（浏览器端到端验收）。[前端架构与引入条件](../../docs/architecture/13-frontend-workbench.md#技术选型与引入条件)

## 目录结构

以下目录树包含当前源码和 MVP 预留位置。仅含 `.gitkeeper` 的目录等待对应功能切片落地，加入首个实现文件时可移除占位文件。

```text
web/flow-pilot-web/
├── e2e/                         浏览器端到端验收
└── src/
    ├── main.tsx                  应用入口
    ├── app/                      应用装配、外壳与主题
    │   └── session/              应用会话与用户作用域
    ├── workbench/                文档身份和工作台公共机制
    │   ├── commands/             命令及目标作用域
    │   ├── layout/               工作区布局
    │   ├── navigation/           工作台导航
    │   └── sessions/             文档会话生命周期和通用编辑契约
    ├── features/                 按业务能力组织的工作区和编辑器
    │   ├── instruments/          仪器登记、选择和连接
    │   ├── measurement/          独立测量、采集历史和恢复
    │   │   └── batches/          固定样品清单和批内测量
    │   ├── methods/              方法编辑和修订
    │   ├── samples/              样品与样品表
    │   ├── scientific-data/      光谱与原始数据浏览
    │   ├── scientific-processing/  计算、重处理和结果追溯
    │   │   └── quantification/   校准曲线、标准组和未知组
    │   ├── workflows/
    │   │   ├── designer/         工作流定义、校验和发布
    │   │   └── runs/             运行监控、人工等待和历史
    │   └── reporting/            报告模板、审核和交付
    ├── shared/                   跨业务能力复用的界面基础
    │   ├── tokens/
    │   ├── ui/
    │   └── adapters/             grid、charts、canvas
    ├── infrastructure/           HTTP、查询缓存、实时通道和客户端存储
    │   ├── http/
    │   ├── query/
    │   ├── realtime/
    │   └── storage/
    └── test/                     Vitest 公共测试配置
```

业务工作区、工作副本和 API 契约由对应的 Feature 持有，跨 Feature 调用通过公开入口。通用 JSON 请求和 SignalR 连接位于 `infrastructure/`。职责划分和验收场景见 [结构与所有权](../../docs/architecture/13-frontend-workbench.md#结构与所有权)和[前端工作台迁移](../../docs/frontend-workbench-migration.md)。

界面设计规范见 [DESIGN.md](DESIGN.md)，本地启动与验证命令见 [开发指南](../../docs/development.md)。

## Windows Wails desktop development

Keep the existing React/Vite development stack running on `127.0.0.1:5173` with the existing Server/DeviceHost configuration. Open a second terminal and run from the frontend directory so Corepack sees the pinned pnpm version:

```powershell
cd web/flow-pilot-web
corepack pnpm desktop:dev
```

Go 1.26+ and Microsoft Edge WebView2 Runtime are required. The first Go build may need to download modules. The browser entry point remains unchanged. The Wails host uses the same React Workbench, proxies `/api`, `/health`, and `/hubs` directly to the local Server (`FLOWPILOT_SERVER_URL`, default `http://127.0.0.1:5100`) with loopback `Host` rewriting, and connects SignalR directly over loopback WebSockets so `wails.localhost` DNS/Fake-IP overrides cannot break API or real-time calls. This is a development launcher, not an offline installer; keep the existing stack running while using it. Start with a simulator or a read-only status check when validating the desktop integration.

The native caption supports drag, minimize, maximize/restore and close. The in-app Exit/Close actions do not close if a document reports unsaved changes; this does not add a system shutdown policy or stop a server-side acquisition.
