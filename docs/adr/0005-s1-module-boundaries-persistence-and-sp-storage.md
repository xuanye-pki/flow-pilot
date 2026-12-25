---
status: accepted
---

# S1 模块适配边界、PostgreSQL 数据栈与受管 `.sp` 原谱持久化方案

为支撑 Flow Pilot 的 S1（独立采集最小闭环：单台预配置 Phoenix 主板的单次独立波长 `Passive Scan` → `DeviceHost` 本地可靠暂存 → Server 受管 `.sp` 原谱与 PostgreSQL 持久化提交），本决策在 [00-first-release-baseline.md](../architecture/00-first-release-baseline.md)、[04-verification-and-release.md](../architecture/04-verification-and-release.md) 与 [ADR-0001](0001-phoenix-protocol-and-simulator-architecture.md)～[ADR-0004](0004-s0-real-hardware-verification-lambda35-peak.md) 的既定边界之上，正式定型 S1 的模块集成边界（NT-01）、PostgreSQL 数据访问栈与多 Schema 锁序、正式 `.sp` 二进制格式、受管文件系统方案 C（含 6 个崩溃窗口恢复协议）以及有界运行与仪器连接生命周期约束。

本文记录已接受的架构与设计选择；涉及目标平台文件系统耐久探针、真实多进程/子进程强杀恢复与真机端到端实测的验收证据统一列于文末“待验证门禁”，在实测通过前不视为已验证实现。

## 核心决策

### 1. S1 参与模块与专用 Integration Adapter 边界（NT-01）

- **参与范围**：S1 仅启用 `FlowPilot.Modules.Measurement`、`FlowPilot.Modules.Instruments` 与 `FlowPilot.Modules.ScientificData` 三个业务模块；其余五个业务模块（`Workflow`、`Samples`、`Methods`、`ScientificProcessing`、`Reporting`）在 S1 保持脚手架空壳。
- **零 BC 互引**：全部八个业务模块之间继续保持**零直接 `ProjectReference`**，不通过放宽 `ModuleBoundaryTests` 允许 `Measurement` 直接引用 `Instruments` 或 `ScientificData`。不提前抽象通用 `FlowPilot.BuildingBlocks`（不为 `TimeProvider` 或跨 BC 事务协调造共享基础库）。
- **协议与适配分离**：
  - 独立版本化的 `FlowPilot.DeviceHost.Protocol` 程序集承载 Server–DeviceHost 的 gRPC/Protobuf 线协议，**不依赖任何业务 BC**。
  - `FlowPilot.Modules.Instruments` **严禁**引用 `.proto`、gRPC 生成类型或厂商 SDK 类型；其对外只暴露业务契约与端口接口。
  - `Server.DeviceHostAdapter` 负责 `Instruments` 端口与 `FlowPilot.DeviceHost.Protocol`（gRPC 双向流）之间的技术转换；`DeviceHost` 引用 `FlowPilot.DeviceHost.Protocol` 与 `FlowPilot.Integrations.PhoenixProtocol`，不引用任何 Server 业务模块。
  - `Server.Integration` 承担跨模块适配层职责（详见下文“2026-12-25 决策修订：全站跨模块适配层（BE-4 / C5a）”）：在 S1 阶段实现 `Measurement` 声明的 Consumer Ports 并调用 `Instruments` 与 `ScientificData` 的公开 `Contracts/`，在全站演进后统一承载跨模块 Adapter 与 Coordinator 运行时外壳；`FlowPilot.Server` 只作为 Composition Root、Endpoints、Hubs 与宿主启动入口，不成为第二业务权威。
- **架构边界门禁**：保留 `ModuleBoundaryTests` 的八 BC 零引用断言，并新增 `IntegrationBoundaryTests`（R5），断言 Adapter 仅依赖已登记的公开契约与 `{Module}Module` 注册类型，禁止触碰模块内部 `Domain`、`Application`、`Repository` 或持久化实现。
- **按真实权威分段可靠短事务**：严禁把 `受理采集 → Arm → 发送 gRPC/SDK → 写受管文件 → 结算` 包裹在单个数据库事务中。按阶段分段提交：
  1. `Measurement` 受理 `AcquisitionRequest`（持久化请求、幂等与状态约束）；
  2. `Instruments` 建立 `InstrumentOperation` / `Armed`（专业准入、`AuthorityEpoch` 与 Intent 持久化）；
  3. `DeviceHost` 在事务外经 gRPC 执行 SDK 并维护本地 SQLite Journal/Spool；
  4. `ScientificData` 执行分块校验、受管文件落盘与 `CommitOperationId` / `Artifact` 提交；
  5. `Measurement` 结合 `Instruments` 证据按原 `OperationId` 对账并受保护提交 `Acquisition` 结算。
  - 同一数据库内确实需要强原子性的跨记录状态转换（如受理采集并建立 `Armed`）可使用同一短事务，但所有写入必须经由各 BC 公开受控入口完成；**同一数据库事务资源不等于同一业务权威**。

### 2. PostgreSQL 数据访问栈、多 Schema 与显式锁序

- **技术栈**：选定 **Npgsql + Dapper + 嵌入式版本化 SQL Migration + PostgreSQL 多 Schema**（`measurement`、`instruments`、`scientific_data`）。Server 在取得机器范围单实例锁（ADR-0003）后按序执行版本化迁移。
- **选型理由**：S1 的核心正确性依赖显式 `SELECT ... FOR UPDATE` 行锁顺序、`SET LOCAL synchronous_commit = on`（且要求数据库 `fsync = on`）、`INSERT ... ON CONFLICT` 幂等约束以及跨三个模块共享短 `NpgsqlTransaction`；Dapper + 显式 SQL 使锁序、隔离边界与高频分块写入 100% 透明可控，避免多 `DbContext` 共享事务与 ChangeTracker 状态耦合。
- **S1 最小表集**：
  - `measurement`：`acquisition_requests`（幂等请求键、冻结 `method_snapshot_json`、状态、版本）、`acquisitions`（`acquisition_id`、`request_id`、`instrument_id`、`operation_id`、`method_snapshot_json`、覆盖状态、已收/预期点数、`artifact_id`、状态、版本）。
  - `instruments`：`host_registrations`（预登记 `device_host_id`、凭据映射、启用标志）、`instruments`（预登记仪器身份与型号/序列号）、`instrument_runtime`（测量互斥状态行、`authority_epoch`、`active_operation_id`、`gate_state`、`requires_operator_confirmation`、版本）、`instrument_operations`（`operation_id`、`device_command_id` 唯一约束、`action_type`/`action_version`/`semantic_digest`、会话代次、状态、版本），以及 S1 过渡期的 `PreSecurityTechnicalConfirmation` 技术确认记录（显式携带 `operatorName`、`reason`、`expectedRuntimeVersion`，不冒充未来 EXT-01 电子签名或正式 Audit Trail）。
  - `scientific_data`：`commit_operations`（`commit_operation_id` 唯一约束、`operation_id`、冻结 `artifact_date_partition`、`state`、`artifact_id`、`content_sha256`、`staging_path`、版本）、`staging_chunks`（唯一键 `(commit_operation_id, stream_id, chunk_index)`、`start_index`、`point_count`、`chunk_sha256`、`byte_offset`、`byte_length`）、`artifacts`（`artifact_id`、`commit_operation_id` 唯一约束、格式、相对路径、`content_sha256`、字节数、`is_partial`、点数、创建时间）。
- **固定行锁顺序**：凡跨越多个业务记录的短事务，统一按以下顺序加锁：
  `acquisition_requests` / `acquisitions` → `instrument_runtime` → `instrument_operations` → `commit_operations`。

### 3. 正式原谱 `.sp` 二进制格式（`Pki.Matchar.DSet` `IDSet2D`）

- 采用项目既有 **`Pki.Matchar.DSet` 二进制线格式**（`"PerkinElmer Spectrum DSet"` 头 + 元数据段 + `DSets` + 校验和），并以显式 X/Y 数组的 **`IDSet2D`** 承载波长扫描数据，从而无损保留 [ADR-0004](0004-s0-real-hardware-verification-lambda35-peak.md) 实测确认的真实离散光栅波长坐标（`±0.012 nm` 步距偏差，严禁对齐为名义等距网格）以及部分谱覆盖信息。
- 在 `flow-pilot` 中按该线格式实现**无反射（白名单维度类型映射，消除 `Activator.CreateInstance(Type.GetType(...))` 风险）、零 `Newtonsoft.Json` 依赖的 .NET 10 编解码器**；完整 `MethodSnapshot`、覆盖状态与权威 SHA-256 同时在元数据与 PostgreSQL 中记录核验。

### 4. 受管文件系统存储方案 C（Durable Chunk ACK + 原子发布 + 恢复门禁清理）

- **冻结目录布局**：
  ```text
  StorageRoot/
  ├── staging/
  │   └── {commitOperationId}/
  │       └── chunks.bin
  └── artifacts/
      └── yyyy/
          └── MM/
              ├── .{artifactId}.{commitOperationId}.sp.tmp
              └── {artifactId}.sp
  ```
  - 正式文件的 `.tmp` 临时副本必须与最终 `{artifactId}.sp` 位于同一目标目录，避免跨目录重命名与多目录元数据同步复杂度。
  - `yyyy/MM` 分区在首次建立 `CommitOperation` 时冻结并持久化于 `commit_operations`，跨月重试不得改变目标路径。
- **五项硬约束**：
  1. **Staging 创建屏障**：首次写入前创建 `staging/{commitOperationId}` 与 `chunks.bin` 并完成目录元数据持久化；不把文件级 `Flush(flushToDisk: true)` 推定为新建目录项已落盘。PostgreSQL 端须保证 `synchronous_commit = on` 且 `fsync = on`。
     Linux 上 Server 启动时先通过发布器建立 `StorageRoot` 的耐久屏障；创建或恢复目录时，从 `/` 到目标目录逐级 `fsync`，包括 `StorageRoot` 的父目录。目录已存在不代表其父目录项已落盘。路径须使用不经符号链接的受管目录；不能完成必要同步时不得启动该存储路径或确认本次交接。
  2. **Chunk 幂等与受控写入**：以 `(CommitOperationId, StreamId, ChunkIndex)` 为唯一逻辑块键，记录 `byte_offset`、`byte_length` 与 `chunk_sha256`。同键同内容幂等返回原 ACK；同键异内容隔离并报冲突。单一 `chunks.bin` 须串行追加或按受保护的确定性偏移写入，禁止并发乱序覆盖。
  3. **两级 ACK 语义**：`AckSpoolRange` 仅证明指定块已由 `ScientificData` 可靠接管（由受保护的 staging 承担保管责任），不意味着可无条件销毁唯一原始数据；在最终 `Artifact` 提交及原始数据保留责任结算前，暂存清理不得破坏该保管责任。
  4. **可恢复的文件发布抽象（`IDurableFilePublisher`）**：底层发布须满足同文件系统原子 no-replace（Linux 评估 `renameat2(RENAME_NOREPLACE)` 及目标文件系统支持 + 父目录 `fsync`；Windows NTFS 不得仅凭普通文件句柄 `FlushFileBuffers` 推定目录元数据耐久，须经目标机实测探针验证，未验证前不启用该路径的强 Durable Commit 语义，可回退数据库持久化暂存；Windows 部分已由 2026-12-01 决策修订放宽）。
  5. **清理与发布互斥**：`ClosedFailed` 必须通过同一 `CommitOperation` 权威门禁（CAS/Fence）与 `Committed` 竞争线性化，确保迟到发布者无法再获提交资格；清理前须核验原始数据保留责任，**已发布但数据库提交未知的正式文件进入恢复核对，严禁按孤儿文件删除**。
- **落盘三阶段序列**：
  - **Phase A（分块可靠接收）**：校验 Chunk → 受控偏移写入 → `Flush(true)` → 必要目录同步 → PostgreSQL 提交 `staging_chunks` → 提交成功后发送精确范围 `AckSpoolRange`。
  - **Phase B（收口与正式发布）**：Seal → 校验完整分块 Manifest → 写入同目录 `.tmp` 并计算 SHA-256 → `Flush(true)` → 同文件系统原子 no-replace 发布为 `{artifactId}.sp` → 目标目录持久化屏障 → PostgreSQL 提交 `artifacts` 与 `commit_operations`。
  - **Phase C（返回与合法清理）**：返回 `ArtifactCommitReceipt` → 生产者按原 `CommitOperationId` 核对 → 确认正式数据保留与引用责任后才允许清理对应 staging。
- **必须覆盖的 6 个崩溃窗口**：

| 崩溃位置 | 恢复原则 |
|---|---|
| 1. 文件已 Flush，DB Chunk 未提交 | 保留或按偏移/摘要核对字节，不得返回新 ACK |
| 2. DB Chunk 已提交，ACK 丢失 | 按原 `(CommitOperationId, StreamId, ChunkIndex)` 重放 ACK |
| 3. `.tmp` 已 Flush，尚未 Rename | 按原 `CommitOperation` 继续完成发布 |
| 4. Rename 完成，DB 未提交 | 核验正式文件摘要与路径，按原 `CommitOperationId` 补交，不生成第二个 `Artifact`，**严禁删除** |
| 5. DB 已提交，`CommitReceipt` 丢失 | 查询原 `CommitOperationId` 返回原 `Artifact` 结果 |
| 6. 清理与迟到发布竞争 | 经 `CommitOperation` 状态 CAS/Fence 线性化仲裁，不允许双赢 |

### 5. S1 实时通道、有界运行阈值与仪器连接生命周期

- **实时观测（Web UI）**：采用 **ASP.NET Core SignalR（WebSocket 传输）** 推送非权威状态与光谱预览增量；连接、重连与页面刷新一律经权威 HTTP GET 从 PostgreSQL/受管文件全量重同步。
- **有界默认参数（均支持配置与测试覆写）**：
  - **Server 后台推进循环**：内存 `Channel` 唤醒 + `PeriodicTimer` 定期重查间隔 **`2 s`**、公平分页上限 **`50`**、单条失败隔离；`2 s` 仅为重查周期，实际最大重新发现时延须在明确负载条件下实测记录。
  - **gRPC 双流**：活性检测 `5 s` / 失联 `15 s`；控制请求超时 `10 s`、拉块超时 `15 s`（通信超时绝不判定物理操作失败）；单批拉取同时受 **`≤ 64 块` 与 `≤ 1 MiB`** 约束（先触及者截止），同时显式限制单消息大小、单块大小与最大在途关联请求数；每流队列上限 `256` 并具明确背压策略，**`Stop` 严格优先且不被普通消息阻塞**。
  - **Host 容量与优雅退出**：按 [ADR-0002](0002-server-devicehost-ipc-journal-and-handoff.md) 预留预计新增写入和安全余量，在采点循环中按时间间隔检查。`3× 估算体积 + 32 MiB` 仍是待验证的初始估算口径，已有文件体积不再单独加到所需空闲空间中。优雅退出总预算 **`10 s`** 覆盖停止、证据保全与关连接，内部等待服从剩余预算，超时不代表物理安全或责任已结算。
- **Phoenix 主板连接生命周期**：Host 启动时恢复本地 Journal/Spool，经唯一 TCP 连接登录为 Exclusive Controller，核验硬件身份并对账。空闲期经同一串行通道执行 `GetSysState`。关闭条件包括优雅退出 `Logout`、异常断连以及受控故障隔离（如 Stop 超时后主动断开，见 ADR-0002）。Branch A 的断连缓冲行为仅适用于 ADR-0004 已验证的型号和固件范围。

### 2026-12-02 仪器管理切片的选择与测量归属（已决定，待实现）

工作站可在数据库中预先登记多台仪器，同一时刻只控制其中一台，按需轮流使用。相对于上述 S1 启动即连接指定仪器的设计，新切片允许操作员在首次扫描前选择并连接目标。DeviceHost 核验实际硬件身份和排他控制权后，仍按现有就绪条件开放扫描。

连续测量沿用当前仪器直到操作员主动切换。扫描前界面显示当前仪器名称和序列号；Server 受理扫描时记录当次选定的仪器身份，后续切换保留历史测量的原归属。原操作的恢复对账仍以原仪器身份为准。

- **切换**：A 正在扫描时，选择 B 不会停止 A。工作站保留 A 的连接，并显示阻止切换的扫描。A 的物理操作核清且原谱可靠交接后才允许切换。释放 A 后若 B 连接失败，显示 B 的失败原因，由操作员重试或重新选择。
- **重启与断网**：正常退出后记住上次使用的仪器，重新打开时预选，由操作员点击连接。异常退出后如有待核对的扫描，DeviceHost 可自动连接原仪器核对原操作。运行中仪器意外断网时，沿用下文的同一仪器重连和恢复门禁。
- **登记维护**：支持新增、编辑和停用。登记资料包括显示名称、预期型号、序列号、主机地址和端口。显示名称可随时修改。更换实体仪器时新建登记并停用旧登记，历史扫描继续关联原仪器。
- **升级**：沿用现有登记的仪器 ID 和历史扫描关联。旧登记缺少显示名称或连接地址时，管理页提示在原登记上补齐，资料齐全后即可选择连接。
- **主动断开**：操作员可单独断开当前仪器，释放控制权。与切换仪器相同，须先核清物理操作并完成原谱可靠交接。修改连接地址或停用当前仪器须先完成断开。
- **多页面扫描**：扫描请求携带操作员在页面上看到的目标仪器身份。Server 受理时核对当前仪器。若页面显示 A 而工作站已切到 B，拒绝本次请求，不下发扫描。页面显示当前仪器 B，待操作员确认后重新发起。

### 2026-11-28 决策修订：仪器重连及独立扫描恢复

以下为已选设计，相关实现和验收待更新。这里的仪器 TCP 会话与 Server–Host gRPC 接入会话分别处理。

1. **确认 TCP 断开**：立即关闭新扫描受理。DeviceHost 留在当前进程内重连，从检测到断开起先尝试快速重连 **5 秒**，到期仍未重新登录就显示仪器离线并进入低频自动重试。窗口只限制快速重连阶段。重连成功后仍须核验同一已登记仪器、排他控制、`Idle` 及旧会话命令隔离。
2. **仅采点超时**：在尚未确认 TCP 断开时关闭新受理，保留原连接和已有证据，提示操作员核对原操作，确有需要时由操作员触发会话重建。已有 Stop 超时隔离规则仍见 ADR-0002。
3. **空闲断连**：无在途扫描、可能已发出的未决命令和待交接原谱时，安全和会话核对通过即可解除该断连造成的阻塞。Server 业务许可等其他门禁继续生效。
4. **断连影响扫描或存在未决责任**：按原标识保全扫描结果和部分谱。当前安全及旧命令隔离经核验，且实际保存的块全部获得精确范围 `Durable ACK` 后，操作员确认一次。确认记录关联受影响的原操作并持久化；后续启动复核通过且无新阻塞时，同一历史 `Unknown` 无需再次确认。操作员可以发起新的独立扫描，原扫描仍按证据标记，`Unknown` 保留为 `Unknown`，未取得的点保留为缺失。重连、重启和确认均不自动续扫或重扫。
5. **对外就绪**：Server 保存确认事实，DeviceHost 按当前证据返回执行资格和阻塞原因。界面在两者均允许后开放新扫描。确认已保存但 Host 未就绪时，显示当前阻塞与下一步，操作员无需重新提交同一次确认。

### 2026-11-30 决策修订：按恢复责任决定人工确认

恢复对账与人工确认不再绑定。自动核验同一已登记仪器、排他控制、`Idle`、旧许可失效、无未决物理命令，以及恢复数据交接完成后，可开放新的独立扫描。Server/Host 重启、废弃锁接管、Host 代次变化、gRPC 重连和单纯待交接数据不单独要求人工确认；仅原操作或现场问题仍需操作员处置时保留确认，例如未确认 `Unknown`、本机 Stop 干预和存储故障。仅 Server–Host 通信中断但原扫描正常完成并可靠交接时，可自动恢复新受理。

自动开放只同步当前许可，不创建人工确认事实，不清除需要人工处置的原操作记录。已经确认的原操作继续按原身份保留处置记录；对账完成与条件消失本身不授权续扫、重扫或继续原任务。目标 Windows、真实仪器和故障恢复的验收仍须独立记录，不因修改本决策而视为通过。

### 2026-12-01 决策修订：Windows 存储根可写即启用文件发布

首发阶段接受较低的 Windows 断电耐久保证，以免默认部署因 `BlockedStoragePublication` 无法采集。生产默认探针改为 `WritableStorageRootProbe`：存储根可创建、可写入并刷盘一个临时探针文件即视为通过。通过后 Windows 与 Linux 一致，数据块写入本地 `chunks.bin`、不再回退数据库暂存，正式 `.sp` 以 `MoveFileExW(MOVEFILE_WRITE_THROUGH)` 原子 no-replace 发布。存储根不可写时仍保持未验证，闸门关闭。

剩余风险：Windows 路径未对目录元数据执行等同 Linux 目录 `fsync` 的屏障，也未经目标机断电实测。断电时新建的 `chunks.bin` 或刚发布的 `.sp` 目录项可能丢失，而对应 `Durable ACK` 已使 `DeviceHost` 清理本地副本。该风险由本修订明确接受；本修订不构成 P02 通过证据。后续增强可补充目录刷盘并在目标机实测后恢复更强保证。

### 2026-12-25 决策修订：全站跨模块适配层与三条防膨胀规则（BE-4 / C5a）

随着 `Workflow`、`Methods`、`Samples`、`ScientificProcessing` 等业务模块落地，继续将 `FlowPilot.Server.Integration` 限制在 S1 三个模块导致后续跨模块适配器与协调器不断堆积在 `FlowPilot.Server` 根目录。现正式修订本 ADR：

- **定位升级**：将 `FlowPilot.Server.Integration` 从“S1 三模块专用适配层”升级为**全站跨模块适配层**，统一承载各业务模块之间的 Adapter 与 Coordinator 运行时外壳（以及观测桥接 `RuntimeGateDeviceHostObserver` 所需依赖 `FlowPilot.HostRuntime`）。`FlowPilot.Server` 仅保留 Composition Root、Minimal API Endpoints、SignalR Hubs 与宿主启动入口；严禁在 `FlowPilot.Server.Integration` 中引入 `Npgsql`、`Dapper`、`Microsoft.AspNetCore.*` 或反向引用 `FlowPilot.Server`。
- **三条防膨胀硬约束（C5a）**：
  1. **按模块对分子目录组织**：所有适配器与协调器外壳须归入对应模块对子目录（如 `Measurement_Instruments/`、`Measurement_ScientificData/`、`Measurement_Methods/`、`Methods_Instruments/`、`Methods_Workflow/`、`Workflow_Samples/`、`Workflow_Methods/`、`Workflow_Measurement/`、`Workflow_ScientificProcessing/`、`ScientificProcessing_ScientificData/`、`Instruments_Measurement/`），禁止平铺堆积于 `FlowPilot.Server` 或 `FlowPilot.Server.Integration` 根目录（根目录仅保留注册入口 `ServerIntegrationRegistration.cs`）。
  2. **仅依赖公开 `Contracts/` 与模块注册类型**：跨模块适配器与协调器只允许引用业务模块的公开 `Contracts/` 类型及 `{Module}Module` 注册类型；`FlowPilot.Server.Integration` 与 `FlowPilot.Server.DeviceHostAdapter` 均受 `IntegrationBoundaryTests`（R5）持续约束，且全部八个业务模块不得向两者授予 `InternalsVisibleTo`。
  3. **协调器仅保留薄运行时外壳**：协调器（如 `WorkflowScanCoordinator`、`WorkflowResultCoordinator`）只负责后台轮询、跨模块调用编排与异常/日志边界；扫描观测状态映射、提交观察窗超时判定（10 秒）、计算结果/恢复状态流转、重复失败去重及登记输入核验等业务规则归属所属模块（`FlowPilot.Modules.Workflow`）的 `Domain/` 或 `Application/`，后续纳入 R7 IL 方法体扫描。
- **保留既有事务与锁序约束**：本次修订不改变既有跨表固定行锁顺序（`acquisition_requests` / `acquisitions` → `instrument_runtime` → `instrument_operations` → `commit_operations`）、短事务原则以及 `Measurement ↔ Instruments` 与 `Workflow ↔ Samples` 的受控跨模块共享事务边界。

## Considered Options

- **允许 `Measurement` 直接 `ProjectReference` `Instruments` 和 `ScientificData`**：需打破既有 BC 零引用边界，后续易演变为模块紧耦合，已否决。
- **采用 EF Core 10 + Npgsql**：强类型聚合映射便利，但在显式行锁顺序、多 BC 共享短 `NpgsqlTransaction` 与高频幂等分块写入上增加了 ChangeTracker 与跨上下文事务复杂度，S1 选定 Npgsql + Dapper + 嵌入式 SQL Migration。
- **采用自定义版本化 JSON（`*.spectrum.v1.json`）或经典 `PEPE` `.sp`（`DSet2DC1DI`）**：JSON 偏离既有 `.sp` 文件生态；经典 `DSet2DC1DI` 为等距 X 网格，无法原生保全 ADR-0004 实测的非均匀离散光栅波长，故采用 `Pki.Matchar.DSet` `IDSet2D` 无反射重写方案。
- **前端使用短间隔 HTTP 轮询**：状态与曲线响应延迟高且无效请求多，改用 SignalR（WebSocket）配合 HTTP GET 权威重同步。

## 待验证门禁（Verification Pending）

以下项目在实测证据登记通过前保持“待验证”状态，不因本 ADR 为 `accepted` 而视为已通过：

1. **Linux CI 自动化门禁**：真实 `Server` + `DeviceHost` + PostgreSQL（`FLOWPILOT_TEST_POSTGRES`）+ 本地文件系统 + `InstrumentSimulator`（`Lambda35Peak_0_4_5_18`），覆盖 UDS & 本机 TCP(mTLS)、`ModuleBoundaryTests` + `IntegrationBoundaryTests`、`FT-01/02/04/07(S1)/13～18`、上述 6 个崩溃窗口（含真实子进程强杀与重启恢复）、真实多进程锁竞争、明确负载下的重新发现时延测量以及本机 CLI 查询/停止。测试接缝采用生产默认 `NoOp` 的窄 DI 钩子，业务代码不判断测试模式。
2. **目标平台存储与耐久探针**：Linux `renameat2(RENAME_NOREPLACE)` / 父目录 `fsync` 实测；Windows NTFS 目录元数据持久化实测（按 2026-12-01 修订，Windows 已默认启用文件路径发布，此项实测转为后续增强的依据）；实测 Spool 新增写入估算、在途检查间隔和磁盘满受控停止。
3. **实体硬件与目标 OS 门禁**：Lambda 35 Peak（`FW 0.4.5.18`）端到端采谱、主动中止、`W3c` 迟到 Stop 和短时/长时断连实测。覆盖空闲自动恢复、扫描受影响后等待 ACK 和确认、历史 `Unknown` 保留以及重启后无需重复确认。Windows 实测 Session 0 服务与 Session 1+ 交互会话跨用户双开及 NTFS ACL UDS。
