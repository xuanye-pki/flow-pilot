# B3 · Scan 发布与只读版本（#11）

- 保存草稿、确认发布是两步。发布使用当前草稿版本和请求 UUID。相同发布主体重试原请求时返回原修订，即使草稿已前进；同一请求 UUID 改用其他目标或草稿版本返回 409。过期的新请求返回 409。新修订、最新修订指针和回执在同一事务提交，每个草稿最多生成一份修订。
- 新修订保留当时的方法名、说明、类型化配置、有效参数和预计采点、速度值（nm/min）、结果单位、语义摘要、能力与校验规则版本、时间和可识别的发布者。匿名环境显示「未记录」，不等于签名或授权。此 Scan 初始实现没有独立处理算法和外部资源引用。既有修订不回填未知的发布来源，不改变旧字段。
- 版本历史可以分别打开 V1、V2；只读文档不需要查询当前能力目录。灯切换波长分「配置」和「有效」，单灯模式下会保留配置值，同时明确标为不生效。

## 验证

使用[隔离的 PostgreSQL 验收环境](../../scripts/check-postgres.sh)。测试包括重复及并发发布、跨主体冲突、迟到的同键重试、不同版本只读回读、旧版执行预检、无效草稿拒绝，以及用测试专属约束使最后一次回执写入故障（验证 V1 指针和行数不变，恢复后相同请求只生成一次 V2）。

```sh
dotnet test tests/Methods.Tests
dotnet test tests/Host.FunctionalTests --filter 'FullyQualifiedName~MethodApiTests|FullyQualifiedName~MethodRevisionSelectionApiTests|FullyQualifiedName~PostgresMigrationTests|FullyQualifiedName~ProductionProgramSmokeTests|FullyQualifiedName~OpenApiContractTests'
pnpm --dir web/flow-pilot-web check
pnpm --dir web/flow-pilot-web exec vitest run --maxWorkers 4
```

浏览器验收使用真实 Server 和全新 PostgreSQL 17.12：在 1440×900 的 Chromium 创建非默认双灯 V1（713.25 nm、480 nm/min、A、切换点 351 nm），确认取消发布不写入，再正式发布；修改方法名并保存单灯 V2（700.5 nm、240 nm/min、%T、配置切换点 357 nm），再发布。结束 Server 进程、以同一隔离数据库重启，使用不复用会话的新 Chromium，从历史打开 V2、再回选 V1，分别检查名称、配置、有效值和只读状态。直接重试 V1 原请求返回原修订，没有把最新指针从 V2 回退。本次不启用 DeviceHost，不验证真机采集、流程集成或外部审批/签名。

本次核对：.NET 10.0.400 构建 0 警告 / 0 错误，29 项 Methods 单测、36 项 PostgreSQL Host 检查、169 项前端测试通过，OpenAPI 类型同步检查通过；真实浏览器发布及重启回读均通过。
