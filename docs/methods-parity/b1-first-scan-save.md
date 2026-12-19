# B1 · 六类配置与 Scan 首存（#9）

- 草稿契约以 `configuration.schemaVersion`、`instrumentModel` 和 `methodType` 区分六种结构。型别、设备型号和科学单位不是 UI 标签；离散点与温度阶段保留稳定 ID 和顺序。服务端拒绝未知形状、版本、机型和值域配对；Lambda 35 Peak 不支持 Thermal Denaturation。
- 首次保存前，新建编辑器保有工作副本；`POST /api/methods/validate` 只校验，不插入。首次保存提交完整配置和请求 UUID。在同一 PostgreSQL 事务写入方法、第一版草稿和首存回执：同 UUID、相同规范化请求返回不可变的首存 v1 回执；同 UUID、不同内容返回 409。即使另一个编辑器已保存 v2，重放也不会提升本地旧副本的版本，后续过期保存会返回 409。结果不明时首次保存和另存为均重放原请求，后续本地编辑不丢。结构正确而暂未配置完整的 Scan 可以先存为草稿；校验和发布仍会明确拦截。
- 本阶段只启用 Lambda 35 Peak 的 Scan 编辑/发布执行链。其他机型的普通 Scan 配置暂不开放（#21），不能套用 Lambda 35 Peak 专用速度码。其他五类不能打开 Scan 表单冒充编辑，也不能发布成 Scan，现阶段的领域配置可通过严格的类型契约保存；Scanning Quant 按实际物理量保存速度（nm/min），不是设备速度码，也不等于完整定量设置（#24）。完整各型 UI、光学配置、样品、附件、校准、处理、输出、资源和真实机型资格由后续子项独立交付。已发布 Scan 保留用于现有执行、工作流消费者的专用只读投影；不是第二套草稿接口。

## 空库验证

仅在团队新建的隔离开发或验收库验证；本变更不提供生产/既有方法迁移。原有迁移与跨模块约束保持不变。0023 在有旧方法的库上明确停止，既不自动清空，也不把旧标签猜测为六类配置。遇到该错误，保留当前库并改用一个经确认的全新开发库，不对共享目标运行清空命令。

优先使用已有的 [PostgreSQL 隔离验收脚本](../../scripts/check-postgres.sh)。如果已有等价的隔离验收 lane，它应提供有显式隔离标识的回环实例；设置 `FLOWPILOT_POSTGRES_ACCEPTANCE=1` 且 `FLOWPILOT_TEST_POSTGRES` 指向具备创建临时测试库权限的隔离实例。在该 lane 中可单独运行：

```sh
dotnet test tests/Host.FunctionalTests --filter 'FullyQualifiedName~FirstMethodSaveIsDurableIdempotentAndIsolatedAcrossTwoEmptyDatabases|FullyQualifiedName~PopulatedLegacyMethodsStopMigrationWithoutChangingRowsOrSchema|FullyQualifiedName~MethodApiTests'
dotnet test tests/Methods.Tests
pnpm --dir web/flow-pilot-web api:export
pnpm --dir web/flow-pilot-web api:generate
pnpm --dir web/flow-pilot-web check
pnpm --dir web/flow-pilot-web exec vitest run src/features/methods --maxWorkers 1
```

真 Server 验收用例每次新建两个独立空库，核对迁移、列、约束，检查校验零残留、并发重试、数值/空字段及服务重启读回。独立的旧库回归检查以已有草稿和发布记录的隔离数据库验证 0023 拒绝、迁移历史和对象定义不变、记录内容不变。另用实际 PostgreSQL 验证各类型结构读取且不会降级派发。对真机执行能力不作证明。
