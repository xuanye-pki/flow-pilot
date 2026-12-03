# Chianti 回放 Spike

本目录维护独立的 Chianti 单样品回放。正式单样品工作流具备相应能力后，再安排迁入正式项目。

## 启动

先安装 [共享前端依赖](../../docs/development.md)，并通过 `FLOWPILOT_CHIANTI_POSTGRES` 提供专用开发数据库连接串。需要单独提供数据库密码时，使用 `PGPASSWORD`。如果目标 Windows 工作站尚未验证存储耐久性，按开发指南设置 `FlowPilot__Storage__AllowDevelopmentUnverifiedWindowsPublication=true`。

从仓库根目录运行：

```powershell
.\spike\chianti\start.ps1
```

脚本启动专用模拟器、Server、DeviceHost 和 Spike 前端。打开 [采集工作台](http://127.0.0.1:5173)，待状态栏显示 **允许新采集** 后进入 [Chianti](http://127.0.0.1:5173/chianti-replay)。运行数据保存在 `spike/chianti/artifacts/runtime/`。Server 和 DeviceHost 沿用单实例锁，启动前结束其他开发实例。

Spike 使用自己的 [Vite 配置](web/vite.config.mts)和 TypeScript 编译入口，通过 `FlowPilotChiantiSpike=true` 的 .NET 构建接入回放源码。回放复用共享测量、原谱查询和科学计算。已发布的 SQL 迁移保留原名和内容，以支持现有数据库的校验记录。

## 验收

从仓库根目录运行：

```powershell
pnpm --dir web/flow-pilot-web exec tsc --noEmit -p ../../spike/chianti/web/tsconfig.json
pnpm --dir web/flow-pilot-web test --config ../../spike/chianti/web/vite.config.mts
pnpm --dir web/flow-pilot-web exec vite build --config ../../spike/chianti/web/vite.config.mts
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj -p:FlowPilotChiantiSpike=true --artifacts-path spike/chianti/artifacts --filter FullyQualifiedName~ChiantiReplayPublishesRunsAndRegistersOneResultFromTheDownloadedSpectrum
```

端到端测试使用 `FLOWPILOT_TEST_POSTGRES` 指向可丢弃的独立测试库。测试会重置相关 schema。回放验证发布、选择样品、制样确认、运行恢复、结果历史和原始 `.sp` 下载。按记录的 2 mm 光程，将原谱在 420、520、620 nm 的吸光度相加后乘以 5。复算值和登记值均须在 `7.7` 的 `1e-5` 绝对容差内，两值相差也须在该容差内。

[回放 API 与后台推进](server/ChiantiReplayEndpoints.cs) · [端到端回归测试](tests/ChiantiReplayTests.cs) · [前端回归测试](web/src/components/ChiantiReplayPage.test.tsx)
