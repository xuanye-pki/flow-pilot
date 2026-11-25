---
status: accepted
---

# Server 与 DeviceHost 最小 IPC、调用前日志与原谱交接契约

为在 S1 真实采集切片中落地 `docs/architecture/00-first-release-baseline.md` 的 Server–Host 最小交接协议，我们在单工作站（Linux / Windows 10+）约束下选定零外部消息中间件的本机 UDS HTTP/2 短 RPC、独立受管 `DeviceHost` 进程、Host 独占单库 SQLite 命令日志与原谱暂存，以及分批块级 Durable ACK 加收口原子发布 Artifact 的交接模型。

## 核心决策

1. **本机 UDS + .NET 原生 HTTP/2 JSON 短 RPC（Server 主动调用 Host）**
   - `FlowPilot.DeviceHost` 作为独立受管进程监听受 OS 权限隔离的本机 Unix Domain Socket（Linux 依赖 socket 文件权限 `0600`/`0660`；Windows 依赖专属父目录 NTFS ACL），并在取得机器范围单实例排他锁后方可清理同路径崩溃残留 socket 文件。
   - `FlowPilot.Server` 作为唯一客户端通过 `SocketsHttpHandler` + `UnixDomainSocketEndPoint` 发起 6 个最小短 RPC（`GetSession`、`DispatchArmedCommand`、`QueryOriginalOperation`、`DispatchStop`、`FetchSpoolChunks`、`AckSpoolRange`）加可选只读事件唤醒流（`WatchEvents`，仅作非权威唤醒，丢失由定期重查兜底）。
   - 不引入消息队列、通用事件总线或 gRPC/Protobuf 代码生成工具链。

2. **Host 独占单库 SQLite（`WAL` + `synchronous = FULL`）承载调用前日志与原谱暂存**
   - `DeviceHost` 严禁直写 Server 的 PostgreSQL；单库 SQLite 统一原子保存 `HostGeneration` / `ConnectionGeneration`、调用前 `Command Journal`、回执与分块 `Spool`（含波长扫描及后续时间驱动扫描的按块 `BLOB`）。
   - 防膨胀治理：建库启用 `PRAGMA auto_vacuum = INCREMENTAL` 并周期执行 `incremental_vacuum(N)`；空闲或达阈值执行 `PRAGMA wal_checkpoint(TRUNCATE)`；每收到 Server 精确范围 `Durable ACK` 即在事务内删除对应 `Spool` 块；已结算且无未决责任的历史日志按保留期滚动清理，**未结算、`Unknown` 或未 ACK 的记录永久禁止清理**。

3. **会话代次 Fencing、调用前日志状态机与语义冲突判定**
   - Host 重启递增持久化 `HostGeneration`（新 `HostSessionId`），仪器重连递增 `ConnectionGeneration`（新 `ConnectionSessionId`）。普通采集/写命令必须匹配当前 `(HostSessionId, ConnectionSessionId, AuthorityEpoch)` 否则拒绝；`QueryOriginalOperation`、`FetchSpoolChunks`、`AckSpoolRange` 与 `DispatchStop` 跨代次放行，确保历史证据与安全停止永不丢失。
   - 以 `DeviceCommandId` 为幂等键，配合由 `ActionType + ActionVersion + 规范化冻结参数` 计算的 `SemanticDigest`：同键同摘要幂等返回原记录与观察（不重调仪器）；同键异摘要拒绝执行并持久化 `SemanticConflict`。
   - 写 socket 前必须完成 `PreInvokeJournaled` 耐久落盘（落盘失败直接返回 `JournalWriteFailed` 且严禁写 socket，可证 `NotExecuted`）；进入写 socket 后若在收到指令层 `Data` 响应前超时、断连或崩溃，必须保持 `Unknown`，不得借 `GetSysState == Idle` 改判 `NotExecuted`。

4. **停止通道隔离与分批块级 Durable ACK**
   - Server 侧安全停止与核对使用独立并发通道，不排在计算/报告队列（并发上限 1）之后；Host 侧在 `Passive Scan` 轮询帧间隙设置高优先级抢占点，优先发送 `CancelStop(0x06/0x02)` 并执行有界排空与 `GetSysState == Idle` 核验，超时无应答则主动断开 TCP 连接以隔离在途迟到帧。
   - Server 拉取块并核验连续性、单调性与 `ChunkDigest`（同索引异值隔离冲突、拒发 ACK）→ 写入受管暂存区并 `Flush(flushToDisk: true)` → PostgreSQL（`synchronous_commit = on`）提交批次接收记录 → 仅在事务提交成功后发送精确范围 `AckSpoolRange`。
   - 采集收口后按 `CommitOperationId` 生成不可变正式原谱文件 → `Flush(flushToDisk: true)` → 原子 `File.Move(..., overwrite: false)` + 父目录刷盘 → PostgreSQL 提交 `Artifact` 与 `CommitOperationId` 映射。提交未知时保留候选文件按原键对账，禁止按“数据库暂未查到引用”或文件年龄清理唯一副本。

## Considered Options

- **本机 UDS + gRPC（Protobuf）**：多路复用清晰，但需额外引入 4 个 gRPC/Protobuf 包与 `.proto` 构建步骤，对仅 6 个本地控制面 RPC 属于过度封装。
- **Loopback TCP（`127.0.0.1`）**：实现直接，但存在本机端口冲突风险，且无法利用文件系统/NTFS ACL 做 OS 级端点隔离。
- **自研追加日志 + 独立块文件 / SQLite 索引 + 外部块文件**：对几十 KB 至数十 MB 的暂存窗口引入双介质崩溃一致性或自研恢复复杂度，收益不及单库 SQLite 原子事务。
- **整谱一次性交接**：虽可减少扫描中 ACK 次数，但无法满足基线部分块 ACK 语义，且不利于平滑演进到长耗时时间驱动扫描。
- **DeviceHost 作为 Server 子进程**：Server 崩溃或重启易误杀在途物理扫描或导致孤儿进程，隔离性弱于独立受管进程。

## Consequences

- **两段式 S1 门禁**：S1 切片编码与模拟器 + 本地 PostgreSQL/文件系统故障验证（`FT-13`～`FT-18`、迟到 Stop、磁盘满、提交未知）可立即启动；但 S1 真机启用必须以真机 W1–W5 实测登记、目标 OS/文件系统耐久探针、目标 PostgreSQL 提交探针与跨会话单实例锁实测全部通过为退出门禁。
- **平台要求**：Windows 部署环境需为 Windows 10 (1803+) / Windows Server 2019+ 且 UDS 路径位于支持 NTFS ACL 与 reparse point 的本机受控目录。
