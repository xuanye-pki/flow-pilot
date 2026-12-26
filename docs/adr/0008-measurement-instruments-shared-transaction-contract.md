---
status: accepted
---

# Measurement ↔ Instruments 共享 PostgreSQL 短事务载体契约

为配合架构治理路线图 `BE-1`（`Measurement` 模块分层）与 `BE-12`（`Instruments` 模块分层）在不破坏 [ADR-0005](0005-s1-module-boundaries-persistence-and-sp-storage.md) 固定行锁顺序与跨模块零 `ProjectReference` 约束的前提下推进，本决策定型两个模块共享同一 PostgreSQL 短事务的 UnitOfWork 事务载体与交接契约。

## 背景与约束

- `Measurement` 与 `Instruments` 之间保持**零直接 `ProjectReference`**，且不提前引入通用 `FlowPilot.BuildingBlocks` 程序集（ADR-0005）。
- 受理独立采集并原子武装仪器操作（`StartAcquisitionAsync`）要求 `acquisition_requests` / `acquisitions` 与 `instrument_runtime` / `instrument_operations` 落在同一个 PostgreSQL 短事务中，且严格遵守 ADR-0005 固定行锁顺序。
- 分层规则要求 `Contracts/` 与 `Application/` 不引用 `Npgsql`、`Dapper` 或 `Infrastructure`；`System.Data.Common` 属于 .NET BCL，允许被 `Contracts/` 与 `Application/` 使用。
- `Methods` 模块的 `IMethodsUnitOfWork` / `IMethodsTransaction` 仅服务于单模块写入（不对外暴露连接或事务对象），而 `Measurement ↔ Instruments` 需要跨模块交接同一底层数据库事务。

## 核心决策

### 1. 事务载体：BCL `DbConnection` + `DbTransaction`

- 沿用既有跨模块公开契约签名，不新增包装 DTO 或共享基础设施程序集：
  - `FlowPilot.Modules.Measurement.Contracts.IAcquisitionInstrumentPort.TryArmOperationInTransactionAsync(DbConnection connection, DbTransaction transaction, ArmInstrumentOperationCommand command, CancellationToken cancellationToken = default)`
  - `FlowPilot.Modules.Instruments.Contracts.IInstrumentRuntimeService.TryArmOperationInTransactionAsync(DbConnection connection, DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default)`
- `FlowPilot.Server.Integration.InstrumentAcquisitionPortAdapter` 原样转发 `(connection, transaction)`，不创建、提交、回滚或释放事务。

### 2. 所有者与参与者双角色模型

| 角色 | 典型模块 | UnitOfWork / Transaction 契约形态 | 生命周期职责 |
| --- | --- | --- | --- |
| **事务所有者（Owner）** | `Measurement`（`BE-1`） | `IMeasurementUnitOfWork.BeginAsync(IsolationLevel, CancellationToken)` 返回 `IMeasurementTransaction`（暴露 `DbConnection Connection`、`DbTransaction Transaction`、`IMeasurementAcquisitionRepository Acquisitions`、`CommitAsync`、`RollbackAsync`、`DisposeAsync`） | 开启 `NpgsqlConnection` 与 `NpgsqlTransaction`，立即执行 `SET LOCAL synchronous_commit = on;`；唯一负责提交、回滚与释放；唯一负责在事务提交后派发内存唤醒信号与实时事件 |
| **所有者 / 参与者双模（Owner / Participant）** | `Instruments`（`BE-12`） | `IInstrumentUnitOfWork` 同时提供：<br>1. `BeginAsync(...)`（独立写操作，如独立 `TryArmOperationAsync`）<br>2. `Enlist(DbConnection connection, DbTransaction transaction)`（受控共享事务参与者，供 `TryArmOperationInTransactionAsync` 直接复用） | 在 `Enlist` 模式下仅校验参数非空并在借用事务上执行 SQL；**严禁**调用提交、回滚或释放借用的 `DbConnection` / `DbTransaction`（`CommitAsync` / `RollbackAsync` 必须抛出 `InvalidOperationException`，`DisposeAsync` 为空操作） |

- `Instruments` 在 `BE-12` 重构时直接实现 `Enlist(connection, transaction)`，即可无缝复用本契约而无需修改 `Measurement`、`Server.Integration` 或公开 `Contracts/` 签名。
- 非 `Armed` 的业务拒绝结果（如 `GateClosed`、`InstrumentBusy`、`UnknownOperationBlocking`、`InstrumentNotFound`）由参与者作为结果值返回，由事务所有者决定回滚。
- 参与者内部抛出的异常向所有者传播，由所有者的 `catch` / `await using` 统一回滚并释放连接。

### 3. 固定行锁顺序与耐久要求（ADR-0005 / FT-07）

凡跨越 `Measurement` 与 `Instruments` 的共享短事务，必须严格按以下顺序加锁：

1. `measurement.acquisition_requests` / `measurement.acquisitions`（`SELECT ... FOR UPDATE`）
2. `instruments.instrument_runtime`（`SELECT ... FOR UPDATE`）
3. `instruments.instrument_operations`（插入或加锁）
4. `scientific_data.commit_operations`（当前 S1 为独立阶段事务，不在 `StartAcquisitionAsync` 中加锁）

- `PostgresMeasurementUnitOfWork.BeginAsync` 在开启事务后立即执行 `SET LOCAL synchronous_commit = on;`，将耐久前提收敛到事务边界，避免单个用例遗漏。
- 幂等键唯一约束冲突（PostgreSQL `23505`）在 `PostgresMeasurementAcquisitionRepository.InsertRequestAsync` 内翻译为模块内部 `DuplicateAcquisitionRequestException`，仅覆盖 `measurement.acquisition_requests` 的并发幂等竞争，不吞没跨模块参与者异常。

### 4. 短事务与外部 I/O 边界

- 数据库事务**严禁**跨越以下操作：
  - `DeviceHost` IPC / gRPC 调用（派发扫描、查询状态、拉取/确认 Spool 分块、停止指令）；
  - 受管 `.sp` 文件系统发布与 `fsync`（`SealAndPublishAsync`、`StageChunkAsync`）；
  - 长时间计算；
  - 内存唤醒信号派发（`ISignalDispatcher`）与实时事件推送（`IAcquisitionEventPublisher`），均须在 `CommitAsync` 之后执行。
- **既有行为备忘（未在 `BE-1` 第 1 步改动）**：`StartAcquisitionAsync` 当前在幂等重放检查之后、插入请求行之前调用 `_scientificDataPort.GetArtifactPublicationReadinessAsync`。由于 `WindowsDurableFilePublisher.GetFormalPublicationReadinessAsync` 内部调用 `EnsureProbeSatisfiedAsync`，该检查可能在首次探针未就绪时接触文件系统。`BE-1` 第 1 步按“不改变既有行为”原则保留原调用位置（确保已受理请求的幂等重放不受存储门禁关闭影响），后续 `BE-1` 第 2 步（Ticket #9）或存储就绪专项可评估是否将该就绪状态缓存为无 I/O 快照或移至事务外。

### 5. 与其他模块模式的对比

- **`Methods`（单模块 UnitOfWork）**：`IMethodsUnitOfWork` / `IMethodsTransaction` 不暴露 `DbConnection` / `DbTransaction`，仅提供模块内仓储与 `AcquireAdvisoryLockAsync`。
- **`Workflow ↔ Samples`（跨模块共享事务）**：目前通过 `IWorkflowSampleInputStore` 传递 `NpgsqlTransaction`；未来如统一 `Workflow` / `Samples` 分层，可直接参照本 ADR 切换为 BCL `DbConnection` + `DbTransaction` 的 Owner / `Enlist` 双模形态。

## 验证说明

- 单元测试（`tests/Measurement.Tests`）仅在边界替身下验证事务调用顺序、共享 `(DbConnection, DbTransaction)` 引用透传、提交/回滚/释放时机与外部 I/O 不落入事务内。
- 真实的固定行锁顺序、并发幂等竞争、事务原子性与 `SET LOCAL synchronous_commit = on` 行为**必须**在设置 `FLOWPILOT_TEST_POSTGRES` 的真实 PostgreSQL 环境下通过 `scripts/check-postgres.sh`（Measurement 集成测试与 Host 功能测试）验证。
