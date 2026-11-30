---
status: accepted
---

# 单工作站运行平台、启动单实例锁与恢复门禁

为满足[首发实施基线](../architecture/00-first-release-baseline.md)与 `FT-02`，本 ADR 记录 S1 的机器范围排他锁、启动顺序、恢复门禁和跨用户、跨会话、跨启动入口验收要求。

2026-11-26 修订：Server 只约束当前主机运行一个实例，改用固定机器范围锁，不再由数据库身份派生；配合 [ADR-0002](0002-server-devicehost-ipc-journal-and-handoff.md) 的 Host 主动连接与 UDS/TCP 配置切换，UDS 监听及残留清理由 Server 负责，Host 锁身份与通信端点解耦。不引入跨机器 Server 排他或自动接管机制。

2026-11-28 修订：Server 与 DeviceHost 统一在启动时取得 OS 锁并持有至退出。首发以受控运行目录为部署前提，取消周期看门狗、扫描前 OS 锁复查及针对运行中锁文件被误删或替换的闭锁机制。仪器排他控制与故障恢复仍由 DeviceHost 核验。本修订为已选设计，相关实现和验收待更新。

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
   - **`FlowPilot.Server`**：固定锁名 `flowpilot-server`，保证当前主机跨用户、会话、服务入口与安装目录最多运行一个 Server 实例；切换数据库、HTTP/gRPC 端口或 DeviceHost 传输配置不得改变锁身份。在连接业务数据库、开放业务 HTTP/gRPC 入口、执行迁移或启动后台推进循环之前取得锁，持锁到退出；不再查询 PostgreSQL 来计算锁名。持锁后校验 gRPC 运行时目录权限，UDS 模式下清理同路径崩溃残留 socket 文件（Linux 清理前须确认为 socket 类型；TCP 模式跳过），再绑定配置的监听端点。未持锁严禁清理 UDS 文件；数据库不可用或启动对账未完成时不得受理新普通设备命令。
   - **`FlowPilot.DeviceHost`**：锁名改为 `flowpilot-devicehost-v1-<sha256_16(canonical_journal_path)>`，绑定规范化本地 SQLite Journal/Spool 路径，不随 UDS 路径、TCP 地址/端口或传输选择改变。启动顺序硬约束为：**`取得机器范围 OS 排他锁` → `校验本地 Journal/Spool 目录所有权与权限/NTFS ACL` → `打开独占 SQLite Journal/Spool 并恢复会话及原责任` → `主动连接 Server 并建立双向流`**。未持锁严禁触碰 SQLite 数据库；Host 不开放 Server 回调或远程 gRPC 监听，不清理 Server 的 UDS 文件，连接及流核对完成前不得接受新普通设备命令。本机查询/停止 CLI 沿用本机 IPC 端点访问边界，不增加产品登录、角色或专用账号/组白名单，只请求此已运行 Host，不自行持有 SDK 或打开 SQLite；停止及来源记录遵守 ADR-0002。
   - **边界**：Server 本机锁不保证不同主机之间互斥。首发数据库与设备仍各由唯一受管 Server 控制；迁移须先停用并隔离旧 Server，再由新 Server 对账，不支持多机并发控制或自动接管存活 Server。将来修改连接配置不等于启用这些能力。

4. **启动对账与恢复门禁（`CanAcceptNewWork`）**
   - 取得锁后先执行启动原责任发现与会话对账，完成前 `CanAcceptNewWork = false`；待恢复的测量任务必须等待操作员人工确认，绝不自动继续测量。
   - **Server–Host 通信门禁（2026-11-30 修订）**：任一有效流失效时关闭新普通受理并撤销旧许可。两流重新鉴别并绑定有效接入会话，自动核验同一仪器、排他控制、`Idle`、旧许可失效、无未决物理命令及恢复数据可靠交接后，无待人工处置事项即可免重启开放新独立扫描。重启、废弃锁接管或 Host 代次变化本身不要求人工确认。原操作 `Unknown`、本机干预和存储故障等仍按实际恢复责任确认一次；不伪造确认记录，不自动续扫或重扫。流活性和仪器健康分别判断。
   - **职责**：Server 保存业务许可、持久化交接与人工确认事实。DeviceHost 根据当前仪器会话、现场安全、原操作和本地数据事实统一推导执行资格和阻塞原因，在实际下发前复核。界面在 Server 和 Host 均就绪后开放新扫描；确认已记录但 Host 尚未就绪时显示当前阻塞和下一步。Host 重启后重新判断各项阻塞，恢复条件满足即解除对应阻塞。
   - 门禁期间保留在途操作的 `DispatchStop`、`QueryOriginalOperation`、`FetchSpoolChunks` 与 `AckSpoolRange` 安全收尾能力，实际发送受可用连接约束。历史证据继续按原身份处理。
   - 正常服务退出先关闭新受理，按 ADR-0002 对当前原操作有界受控停止并保全可靠部分谱及未 ACK 副本，再关闭仪器连接。Host 持有本机锁直到退出，不通过 CLI 另起 SDK 控制者；超时或强制结束不得被视为物理安全/责任结算证据，重启仍走原责任恢复。

## Considered Options

- **全平台统一使用锁文件（`FileShare.None`）**：实现更统一，但在 Windows 上不如 `Global\` Mutex 天然跨越 Session 0 与桌面会话、免疫路径配置偏差与文件句柄外部干扰，且无法原生通过 `AbandonedMutexException` 区分前任异常崩溃。
- **按数据库身份或连接字符串派生 Server 锁名**：原设计允许同机不同数据库各运行一个 Server，与当前“每台主机只运行一个 Server”的决定不同；改用固定锁名，同时移除数据库身份查询前置步骤。
- **两阶段引导锁 + 独立数据库身份元数据表 / 数据库心跳观测**：本机单实例由启动时取得并长期持有的 OS 锁满足。
- **周期看门狗和下发前复查 OS 锁**：首发依赖锁持续持有与受控目录，取消原定的运行期探测和误删恢复要求。

## Consequences

- **`FT-02` 两段式验收门禁**：
  - **Linux 开发/CI 必测**：服务/用户 A 与用户 B/命令行跨入口双开（即使使用不同数据库、HTTP/gRPC 端口或安装目录也须拦截）；同一 Journal/Spool 分别以 UDS/TCP 启动 Host 的双开拦截；`SIGKILL` 崩溃后重新取锁，Server 在 UDS 模式下清理残留 socket，随后按原责任对账且不得自动续扫；
  - **Windows 目标机实测门禁**：Windows Service（Session 0）与交互式桌面/RDP（Session 1+，含跨用户）双开拦截及 `TerminateProcess` 后 `AbandonedMutex` 接管与对账；在目标机实测登记通过前，Windows 生产启动入口不登记为已验收。
- **运维前提**：Linux 生产部署须确保 `/run/flow-pilot/locks/` 由受控服务目录管理且不被外部定时任务清理；Windows 生产部署须为 `C:\ProgramData\FlowPilot\run\` 配置受控 NTFS ACL。
