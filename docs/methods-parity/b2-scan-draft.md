# B2 · Scan 草稿校验、追加保存与重开（#10）

- 新建未保存的 Scan 与已有草稿都由 Server 校验。候选校验不写库；对已保存草稿可校验当前提交的候选，也可用无正文请求校验已存版本。错误返回字段位置、稳定错误码和 `severity: error`；合法扫描返回预计采点数和生效灯切换波长。
- 首次及后续草稿保存使用相同的波长、精度、速率与采样间隔、狭缝和测量模式规则。超界、超精度或非法组合直接请求也会被拒绝。只允许显式不完整的灯设置留在草稿（双灯尚未填写切换点，或尚未选择任何灯），完整校验及发布仍拒绝；单灯模式不校验未启用的切换点。
- `0024` 增加版本快照。每次成功首存或带预期版本的保存，当前草稿和自己的新快照在同一事务写入；被拒、旧版本、首存重放不新增快照。已存在的 0023 方法只补迁移时的当前版本，保持现有数据和首存回执，不虚构以前被覆盖的草稿。回填里的时间和人员仅是旧表最后一次方法更新的元数据，也可能来自移目录或发布，不代表可验证的草稿保存时间或作者。未增加历史查询 UI；草稿版本不等同正式发布修订。

## 复现

在 [隔离 PostgreSQL 验收环境](../../scripts/check-postgres.sh) 执行；不要对共享测试数据库、生产环境或真机运行。

```sh
dotnet test tests/Methods.Tests
dotnet test tests/Host.FunctionalTests --filter 'FullyQualifiedName~MethodApiTests|FullyQualifiedName~MethodRevisionSelectionApiTests|FullyQualifiedName~OpenApiContractTests|FullyQualifiedName~ProductionProgramSmokeTests|FullyQualifiedName~PostgresMigrationTests'
pnpm --dir web/flow-pilot-web check
pnpm --dir web/flow-pilot-web exec vitest run --maxWorkers 4
```

真实浏览器截图对照（1440×900，DPR 1，使用当前 Flow Pilot 工作台而非参考演示数据）：

1. 两个方法各用独立标签。对 A 输入超精度 `712.351 nm` 并保存，确认 400、字段标错、原文本保留；B 另存 `676.5 nm` 后切回 A，A 的原本输入仍在。截图 `01-invalid-input-preserved.png`。
2. A 修改为 `712.35 → 212.10 nm`、间隔 `0.25 nm`，验证 `2002` 预计采点，按预期 v1 保存，取得 v2。截图 `02-saved-before-restart.png`。通过真实 API 保存有稳定 ID 的离散配置，并在 v2 改变顺序，核对读回，不宣称该类型界面已交付。
3. 退出 Server 正式进程，以同一隔离 PostgreSQL 重启；第二个新 Chromium 上下文不复用 cookies 或本地状态。方法库重开 A，字段数值、nm / nm/min 单位、v2 与完整 JSON 保持；对 A 提交非法间隔得到 400，旧版本得到 409，回读仍相同；离散波长精度与顺序也不变。截图 `03-reopened-after-restart.png`。

截图对照的是同一目标页面重启前后，不代表 D1/其他方法 UI 已达到参考版 1:1；固定参考版采集、校验截图及视觉条件在 [A1 基准](a1-visual-baseline.md)。未触发设备操作，未验证正式执行资格或范围外的型号/仪器集成。

本次核对：.NET 10.0.400 编译 0 警告 / 0 错误；29 项 Methods 单测、31 项真实 PostgreSQL 17.12 Host 检查及 168 项前端测试通过，生成接口和 TypeScript 检查通过。新增 Host 检查直接比对真正的 PostgreSQL 版本快照：v1 未被修改、合法保存追加 v2、无效和旧版本写入未新增记录。另在新建隔离库从 0023 有 v4 方法过渡至 0024，确认当前 v4 和原首存 v1 回执未改，历史仅补 v4。浏览器的两次启动验证均通过。未运行设备采集或发布、工作流绑定的新验收，分别由后续任务验证。

复审回归：单连接池中的过期保存返回 409，草稿不存在返回 404，不再等待第二个连接。已被 0023 接受的 v1 首存按原请求重试仍返回原回执；同一键更换内容返回 409，新键发送相同超精度配置返回 400。升级时已有的 v4 数据和单条基线快照均不变。
