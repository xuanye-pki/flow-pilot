# Flow Pilot Web

Flow Pilot 的浏览器端紫外可见（UV/Vis）分光光度计工作台。当前提供仪器管理、实时独立测量、状态与恢复、采集历史和原始光谱下载。前端通过 Server 的应用 API 发起请求和读取状态。Server 负责业务受理与正式结果，DeviceHost 独占仪器 SDK。

前端的结构、所有权与技术方向见[前端架构](../../docs/architecture/13-frontend-workbench.md)。依赖及实际版本见 [package.json](package.json) 和 [pnpm-lock.yaml](pnpm-lock.yaml)。界面规范见 [DESIGN.md](DESIGN.md)，本地启动与验证见[开发指南](../../docs/development.md)，候选验收场景见[前端验收参考](../../docs/architecture/04-verification-and-release.md#前端候选验收场景)。

## Windows Wails desktop development

Keep the existing React/Vite development stack running on `127.0.0.1:5273` (or set `FRONTEND_DEVSERVER_URL` if using a different port) with the existing Server/DeviceHost configuration. Open a second terminal and run from the frontend directory so Corepack sees the pinned pnpm version:

```powershell
cd web/flow-pilot-web
corepack pnpm desktop:dev
```

Go 1.26+ and Microsoft Edge WebView2 Runtime are required. The first Go build may need to download modules. The browser entry point remains unchanged. The Wails host uses the same React Workbench, proxies `/api`, `/health`, and `/hubs` directly to the local Server (`FLOWPILOT_SERVER_URL`, default `http://127.0.0.1:5100`) with loopback `Host` rewriting, and connects SignalR directly over loopback WebSockets so `wails.localhost` DNS/Fake-IP overrides cannot break API or real-time calls. This is a development launcher, not an offline installer; keep the existing stack running while using it. Start with a simulator or a read-only status check when validating the desktop integration.

The native caption supports drag, minimize, maximize/restore and close. The in-app Exit/Close actions do not close if a document reports unsaved changes; this does not add a system shutdown policy or stop a server-side acquisition.
