# 仪器管理验收记录

规格见 [#50](https://github.com/xuanye-pki/flow-pilot/issues/50)，验收票见 [#56](https://github.com/xuanye-pki/flow-pilot/issues/56)。记录日期为 2026-12-02（上海时间）。

## 自动化

使用真实 PostgreSQL 17、Server、DeviceHost 和受管原谱存储，仪器边界使用两台 Phoenix 模拟器。定向运行：

```powershell
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~ManagedSelection|FullyQualifiedName~InstrumentRegistrationPersists'
```

全量 `dotnet test FlowPilot.sln --no-restore -m:1` 通过 304 项。前端生产构建和 21 项 Vitest 通过。

| 用例 | 核对内容 |
| --- | --- |
| `InstrumentRegistrationPersistsAndLegacyRegistrationCanBeCompletedInPlace` | V5 结构升级、原登记 ID、同一采集历史与原谱字节保留、两台仪器登记 |
| `ManagedSelectionScansBBAAndRejectsBusySwitchAndStaleBrowserWithoutDeviceCommands` | 无选择时的受管接入、B/B/A 物理命令和 .sp、忙碌切换、旧页面、并发切换、维护、离线及身份和排他失败 |
| `ManagedSelectionFencesTheOldSessionWhenTheLogoutReplyIsLost` | 退出登录回执超时后保留原选择，旧连接失效，重新核验原仪器的排他控制 |
| `ManagedSelectionRecoversOnlyTheOriginalInstrumentAndPreselectsAfterIdleRestart` | B 断网后的新连接会话、Server 与 DeviceHost 异常退出、升级后补齐 B 登记触发恢复、B 的部分原谱和原操作、空闲重启后的预选 |

## 浏览器验收

Windows 上使用 Chrome 155、两个独立浏览器会话、两台回环 Phoenix 模拟器和专用 PostgreSQL。A 为 `SIM-BROWSER-A`（57151），B 为 `SIM-BROWSER-B`（57152），型号均为 `GA`，固件配置为 `0.4.5.18`。离线登记端口为 57153。原始证据保存在本次工作区的 `artifacts/spec50-browser/`。

| 步骤 | 预期与实测 | 证据 |
| --- | --- | --- |
| 打开工作站，用页面登记 A、B 和离线目标 | 初始双流接入，扫描禁用，模拟器未收到登录。三项登记均出现在选择列表 | `simulators.log`、`01-two-scans-on-b.png` |
| 选择 B，核对身份，连续扫描两次 | 页面显示 B 的名称和序列号，仅 B 接收两条扫描命令，两次均完成并关联原谱 | `01-two-scans-on-b.png`、`simulators.log`、`history.json` |
| 保留第二页的 B 状态，第一页面切到 A，再从第二页提交 | 第二页收到 HTTP 409 `CurrentInstrumentChanged` 并刷新到 A。提交前后物理扫描计数均为 2 | `02-stale-page-before-switch.png`、`03-stale-scan-rejected.png`、`simulators.log` |
| 在 A 上新扫一次，再切到不可达地址 | 只有 A 新增一条扫描，历史关联 A 的原谱。离线目标显示具体连接失败，扫描禁用 | `04-scan-on-a.png`、`05-offline-target.png`、`history.json`、`simulators.log` |

第二页仅拦截 SignalR 协商以制造旧页面，扫描提交经过真实 HTTP 入口。初次连接 B 时页面一度滞留在对账中，校正了并发刷新覆盖较新状态的问题并补了回归。以手动同步恢复该页面后继续验证 B/B/A。随后切到 A 时页面自动达到可扫描状态。

## 隔离真机验收

状态为待验。此次工作使用模拟器，尚无属于 #56 的实体仪器身份、控制权或故障恢复证据。

在已确认控制权的隔离环境执行下表。记录构建、OS、数据库和存储路径、设备型号、序列号、固件、测试时间及每步实际结果。适用的物理安全和证据要求见 [S1 手动验收](s1-manual-acceptance.md)。

| 步骤 | 预期 | 实测 |
| --- | --- | --- |
| 登记两台同型号实体仪器，连接 B 并读回身份 | B 的实际型号与序列号匹配，DeviceHost 取得排他控制 | 待验 |
| B 扫描后等待原谱交接，断开后切换 A | B 的控制权已释放，A 获得控制，历史保持各自设备归属 | 待验 |
| 对空闲 B 注入链路中断并恢复 | 仅在 B 上重连，旧许可失效，就绪恢复后才可新扫 | 待验 |
| 隔离设备上复核扫描中断或异常退出 | 原仪器、原操作和已保全原谱按原身份对账，全程无自动重扫 | 待验 |
