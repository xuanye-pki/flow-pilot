---
status: accepted
---

# 单工作站运行平台、单实例排他锁与运行期闭锁边界

为满足 `docs/architecture/00-first-release-baseline.md` 中的“机器范围排他锁”及 `FT-02`（跨用户、跨会话与不同服务启动入口的重复启动拦截，以及独占资格丢失后的关闭新受理与恢复要求），我们在单工作站前提下明确 S1 受支持的运行平台、原生 OS 排他锁原语、数据库/UDS 绑定规则、单向闭锁机制与 `FT-02` 两段式验收边界。

## 核心决策

1. **受支持运行平台、启动入口与禁用边界**
   - **生产受支持入口**：
     - **Windows 10 (1803+) / Windows Server 2019+**：以 Windows Service 为生产运行入口，并实测拦截同机交互式控制台（含同用户及跨用户/RDP 会话）误启第二个实例；
     - **Linux（systemd 发行版）**：以 systemd system service 为生产运行入口（同时作为开发与 CI 自动化验收主环境），并实测拦截同机交互式终端（含同用户及跨用户）误启第二个实例。
   - **开发/联调入口**：与生产入口共用同一套机器范围排他锁，禁止“开发模式跳过锁”。
   - **首发明确禁用边界**：容器/独立命名空间与宿主机混跑（Docker/Podman/WSL）、网络文件系统（NFS/SMB）承载锁文件或 UDS、macOS，以及任何未经目标平台跨用户/服务入口实测证明的启动方式。

2. **机器范围 OS 排他锁原语与路径权限规范**
   - **Linux**：在固定受控本地目录 `/run/flow-pilot/locks/<lock-name>.lock`（生产由 systemd `RuntimeDirectory=flow-pilot` 或安装配置预设专用服务账号归属，禁止生产落入 `/tmp`；测试允许显式指定独立本地临时目录）上使用 `flock(LOCK_EX | LOCK_NB)` 持锁至进程退出，**严禁 `unlink` 锁文件**以防 inode 替换造成双开。
   - **Windows**：使用内核级命名互斥体 `Global\<lock-name>`（天然跨越 Session 0 服务与 Session 1+ 交互会话）；UDS 与伴生运行时目录固定位于受控 NTFS ACL 目录 `C:\ProgramData\FlowPilot\run\`。
   - **异常边界**：锁已被占用或遇权限拒绝（`EACCES` / `UnauthorizedAccessException`）一律视为“无法取得独占资格”，记录明确错误并立即非零退出（fail-fast）；Windows 捕获 `AbandonedMutexException` 表示前任异常崩溃且 OS 已移交锁，当前进程保留持锁、记录异常退出日志并进入正常启动对账。

3. **锁身份绑定与不可颠倒的启动顺序**
   - **`FlowPilot.Server`**：锁名 `flowpilot-server-v1-<sha256_16(pg_oid:db_name:port)>`。在开放任何业务 HTTP 入口、执行迁移或启动后台推进循环之前，先只读连接目标 PostgreSQL 查询 `(pg_database.oid, current_database(), port)` 一步派生确定性 OS 锁名并持锁；数据库不可达时拒绝进入可受理状态。PostgreSQL advisory lock 绝不作为首发唯一排他依据。
   - **`FlowPilot.DeviceHost`**：锁名 `flowpilot-devicehost-v1-<sha256_16(canonical_uds_path)>`。启动顺序硬约束为：**`取得机器范围 OS 排他锁` → `校验 UDS 父目录所有权与权限/NTFS ACL` → `清理同路径崩溃残留 UDS 文件`（Linux 清理前须确认为 socket 类型）→ `bind/listen UDS` → `打开独占 SQLite Journal/Spool`**。未持锁前严禁触碰 UDS 文件或 SQLite 数据库。

4. **启动对账与运行期单向闭锁（`CanAcceptNewWork`）**
   - 取得锁后先执行启动原责任发现与会话对账，完成前 `CanAcceptNewWork = false`；待恢复的测量任务必须等待操作员人工确认，绝不自动继续测量。
   - 运行期仅监测两类本机真实信号：① Linux 锁文件 `(dev, ino)` 完整性校验（防外部误删/替换锁文件，Windows 检查句柄有效）；② `ADR-0002` 已有的 `DeviceHost` 失联或 `HostGeneration` 非预期跳变。不做数据库心跳框架。
   - 一旦触发独占资格丢失或无法确认，`CanAcceptNewWork` **单向不可逆置为 `false`**：立即拒绝所有新的普通受理与新的 `DispatchArmedCommand`，但保留已在途操作的 `DispatchStop`、`QueryOriginalOperation`、`FetchSpoolChunks` 与 `AckSpoolRange` 安全收尾能力；进程内不允许原地自动复原，必须排查后重启走完整恢复流程。

## Considered Options

- **全平台统一使用锁文件（`FileShare.None`）**：实现更统一，但在 Windows 上不如 `Global\` Mutex 天然跨越 Session 0 与桌面会话、免疫路径配置偏差与文件句柄外部干扰，且无法原生通过 `AbandonedMutexException` 区分前任异常崩溃。
- **仅哈希连接字符串作为 Server 锁名**：`localhost` 与 `127.0.0.1`、不同 PG 用户名或参数顺序差异会算出不同锁名，导致同一物理库被双实例并发写入。
- **两阶段引导锁 + 独立数据库身份元数据表 / 数据库心跳观测**：在单机工作站场景下引入了不必要的建表、引导锁切换与分布式式心跳复杂度，收益不及单步只读查 `pg_database.oid` 与本机单向闭锁开关。
- **运行期失锁后直接硬杀进程或允许原地自动重获锁**：硬杀会切断正在进行的 `DispatchStop` 与原谱 `ACK` 收尾；原地自动重获锁则违背“重获资格不自动续扫、须对账并人工确认”的基线约束。

## Consequences

- **`FT-02` 两段式验收门禁**：
  - **Linux 开发/CI 必测**：服务/用户 A 与用户 B/命令行跨入口双开（含故意切换 `localhost`/`127.0.0.1` 连同一 PG 库）、`SIGKILL` 崩溃重获锁与残留 UDS 清理（不自动续扫）、以及删除锁文件 / `HostGeneration` 跳变触发的单向 `CanAcceptNewWork = false` 故障注入；
  - **Windows 目标机实测门禁**：Windows Service（Session 0）与交互式桌面/RDP（Session 1+，含跨用户）双开拦截及 `TerminateProcess` 后 `AbandonedMutex` 接管与对账；在目标机实测登记通过前，Windows 生产启动入口不登记为已验收。
- **运维前提**：Linux 生产部署须确保 `/run/flow-pilot/locks/` 由受控服务目录管理且不被外部定时任务清理；Windows 生产部署须为 `C:\ProgramData\FlowPilot\run\` 配置受控 NTFS ACL。
