---
status: accepted
---

# 单工作站运行平台、单实例排他锁与运行期恢复门禁

为满足 `docs/architecture/00-first-release-baseline.md` 中的“机器范围排他锁”及 `FT-02`（跨用户、跨会话与不同服务启动入口的重复启动拦截，以及独占资格丢失后的关闭新受理与恢复要求），我们在单工作站前提下明确 S1 受支持的运行平台、原生 OS 排他锁原语、锁身份规则、单向闭锁机制与 `FT-02` 两段式验收边界。

2026-11-26 修订：Server 只约束当前主机运行一个实例，改用固定机器范围锁，不再由数据库身份派生；配合 [ADR-0002](0002-server-devicehost-ipc-journal-and-handoff.md) 的 Host 主动连接与 UDS/TCP 配置切换，UDS 监听及残留清理由 Server 负责，Host 锁身份与通信端点解耦。不引入跨机器 Server 排他或自动接管机制。

第一轮评审进一步修订：将通信故障与本机排他资格失效分开。通信恢复经对账和操作员确认可免重启恢复新受理；排他资格丢失或无法确认仍在当前进程内不可逆闭锁，必须重启。该变更取代原“有效控制流断开也一律必须重启”的要求。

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

4. **启动对账、通信恢复与排他失效闭锁（`CanAcceptNewWork`）**
   - 取得锁后先执行启动原责任发现与会话对账，完成前 `CanAcceptNewWork = false`；待恢复的测量任务必须等待操作员人工确认，绝不自动继续测量。
   - **通信门禁**：有效控制流、原谱流任一连接失效或对端失联时立即令 `CanAcceptNewWork = false`，拒绝新普通受理和新的 `DispatchArmedCommand`；保留原责任及未 ACK 数据，Host 按 ADR-0002 在资源允许时收尾当前有限波长扫描，控制流可用时继续允许停止/查询。可自动重连、恢复证据交接，但只有两流重新鉴别并绑定有效接入会话、本次积压全部获 Durable ACK、原责任对账完成、当前设备安全与旧控制隔离已核验并经操作员确认后，才允许免重启恢复新受理。Unknown 不因人工确认解除；原谱连接重建不产生新物理操作。
   - **排他资格失效**：Linux 锁文件 `(dev, ino)` 完整性异常（防外部误删/替换锁文件）、Windows 持锁句柄失效等导致本机排他资格丢失或无法确认时，`CanAcceptNewWork` 在当前进程中**单向不可逆置为 `false`**；不允许原地重获锁后解锁，必须排查后重启走完整恢复流程。通信重连或人工确认不能解除该闭锁。
   - `HostGeneration` 非预期变化触发新 Host 会话及旧物理访问核对，不得按普通通信重连恢复旧许可。流活性检测与本机锁完整性分别观测，HTTP/2 连通不证明业务循环或仪器健康；具体活性间隔及失联阈值随切片确定，不做数据库心跳框架。
   - 两类门禁期间均保留已在途操作的 `DispatchStop`、`QueryOriginalOperation`、`FetchSpoolChunks` 与 `AckSpoolRange` 安全收尾能力，实际发送受可用连接约束；不能宣称断网后仍能远程停止。新受理许可不替代每项业务和物理动作的原有门禁。
   - 正常服务退出先关闭新受理，按 ADR-0002 对当前原操作有界受控停止并保全可靠部分谱及未 ACK 副本，再关闭仪器连接。Host 持有本机锁直到退出，不通过 CLI 另起 SDK 控制者；超时或强制结束不得被视为物理安全/责任结算证据，重启仍走原责任恢复。

## Considered Options

- **全平台统一使用锁文件（`FileShare.None`）**：实现更统一，但在 Windows 上不如 `Global\` Mutex 天然跨越 Session 0 与桌面会话、免疫路径配置偏差与文件句柄外部干扰，且无法原生通过 `AbandonedMutexException` 区分前任异常崩溃。
- **按数据库身份或连接字符串派生 Server 锁名**：原设计允许同机不同数据库各运行一个 Server，与当前“每台主机只运行一个 Server”的决定不同；改用固定锁名，同时移除数据库身份查询前置步骤。
- **两阶段引导锁 + 独立数据库身份元数据表 / 数据库心跳观测**：对本机单实例要求引入不必要的身份表、引导锁切换与心跳复杂度，采用固定 OS 锁与本机单向闭锁开关即可。
- **通信故障与排他资格失效共用永久闭锁**：会使一次短暂断流也必须重启，且 Host 重启可能切断仍可保全的仪器扫描；采用可经对账及人工确认解除的通信门禁，同时保留排他失效的不可逆闭锁。
- **运行期失锁后直接硬杀进程或允许原地自动重获锁**：硬杀会切断正在进行的 `DispatchStop` 与原谱 `ACK` 收尾；原地自动重获锁则违背排他失效后必须重启并核对原责任的约束。

## Consequences

- **`FT-02` 两段式验收门禁**：
  - **Linux 开发/CI 必测**：服务/用户 A 与用户 B/命令行跨入口双开（即使使用不同数据库、HTTP/gRPC 端口或安装目录也须拦截）；同一 Journal/Spool 分别以 UDS/TCP 启动 Host 的双开拦截；`SIGKILL` 崩溃重获锁与 Server 在 UDS 模式下清理残留 socket（Host 不清理、不自动续扫）；删除锁文件触发不可逆闭锁且通信恢复不能解除；有效控制流断开关闭新受理，对账及人工确认前不恢复、条件满足后可免重启恢复；`HostGeneration` 跳变必须核对新会话和旧物理访问，不复活旧许可；
  - **Windows 目标机实测门禁**：Windows Service（Session 0）与交互式桌面/RDP（Session 1+，含跨用户）双开拦截及 `TerminateProcess` 后 `AbandonedMutex` 接管与对账；在目标机实测登记通过前，Windows 生产启动入口不登记为已验收。
- **运维前提**：Linux 生产部署须确保 `/run/flow-pilot/locks/` 由受控服务目录管理且不被外部定时任务清理；Windows 生产部署须为 `C:\ProgramData\FlowPilot\run\` 配置受控 NTFS ACL。
