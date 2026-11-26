---
status: accepted
---

# S0 真机能力核验结论与 S1 DeviceHost 契约约束（Lambda 35 Peak / FW 0.4.5.18）

基于 `FlowPilot.S0Probe.Cli` 对实体仪器（`Model=GA`、`SN=35PM26101201`、`FW=0.4.5.18`、`HW=01`，TCP 端口 `7000`）完成的 W1–W5 全窗口实测证据，正式定型首发仪器的真实物理排他、受控中止、断连恢复边界及 S1 `FlowPilot.DeviceHost` 必须遵守的协议契约。

## 实测证据摘要（2026-11-26）

| 窗口 | Run ID | 结果 | 实测关键证据 |
|---|---|---|---|
| **W1** 基线扫描 | `20261126T052708183Z_real-hardware_ab08da` | **Passed** (27.9 s) | `Speed480`，`600 → 400 nm`（1 nm 步长），`201/201` 点（483 chunks），0 起始连续且严格降序；实测端点 `600.0115 → 400.0016 nm`，步长 `0.9769–1.0171 nm`，最大残差 `1.184e-2 nm`（RMS `6.849e-3 nm`）；扫后回 `Idle`，`Logout=True` |
| **W2** 排他冲突 | `20261126T052736568Z_real-hardware_a639b9` | **Passed** (30.0 s) | `Conclusion = Enforced`：`IdleHold` 与 `ActiveScan` 阶段次连接均收到 `0xF0/0xF1` 占用通知并被仪器主动踢断；主控身份与 `201/201` 点完整谱未受影响 |
| **W3** 主动中止与竞争 | `20261126T052807033Z_real-hardware_7bad51` | **Passed** (8.6 s) | **W3a**：中止前 8 点，`CancelStop` 在 45.5 ms 内返回 `Ack + MoreData + Success`，后续 `ScanPassiveRead(8)` 返回 `CommandNotExecuted`（`0x08`），`GetSysState=Idle`，判定 `Interrupted` 并保全 8 点；**W3b**：6 点窄区间自然完成保全 `6/6` 点，判定 `Completed` |
| **W4** 断连与重连 | `20261126T052816178Z_real-hardware_e470fb` | **Passed** (6.5 s) | **W4a**：发 `ScanPassive` 后断连重连，状态 `Idle`，归类 `Unknown`；**W4b**：确认 8 点后强断 TCP，1 s 后重连登录一次成功（断连前会话已自动注销），`GetSysState=Idle`，`ScanPassiveRead(8)` 返回空 `MoreData (0 points)`，确认 **Branch A（断连清空缓冲）**，结算 `Interrupted` 并保全断连前 8 点 |
| **W5** 幂等与错误 | `20261126T052823146Z_real-hardware_d93f02` | **Passed** (33.3 s) | `201/201` 点完整；同索引 `StartIndex=0` 重读去重 8 点；游标回退与跳读均返回 `InvalidParameter`；未登录 `ScanPassive` 返回 `NotLogin`；忙态并发 `ScanPassive` 返回 `SystemBusy` |

## 确认的固件真实行为与 R0–R4 定级

1. **全机单 TCP 连接硬排他（L3 Physical Fencing 成立基础）**
   - 只要已有任意一条 TCP 连接存在（即使尚未 `UserLogin`），第二条 TCP 连接发送命令时，固件立即推送非请求帧 `0xF0/0xF1`（载荷：`ResponseType.Success` + 4 字节小端占用者 IPv4 + 1 字节 `LoginSource` + UTF-8 用户名）并主动断开次连接。
   - **S1 约束**：`DeviceHost` 必须为每台物理仪器维护单一受管 TCP 连接，禁止并发建立辅助连接做状态轮询。

2. **`UserLogin(Logout)` 主动关闭 TCP 连接**
   - `UserLogin(Logout)` 返回 `Success` 后，仪器侧随即关闭当前 TCP socket。
   - **S1 约束**：`DeviceHost` 在登出成功后必须主动释放当前 TCP 连接，下一次业务操作须建立新连接再登录。

3. **`CancelStop` 立即终止任务并清空未读尾部缓冲**
   - `CancelStop(0x06/0x02)` 返回 `Ack → MoreData → Success` 后即清空当前 Passive Scan 任务，后续 `ScanPassiveRead` 返回 `CommandNotExecuted`（`0x08`），`GetSysState` 回到 `Idle`。
   - **S1 约束**：`DeviceHost` 收到 `CancelStop` `Success` 后将 `CommandNotExecuted` 视为合法的停止闭合，仅保全中止前已确认读出并可靠暂存的部分光谱。

4. **TCP 断连属于 Branch A（不可跨断连续读）且 `Idle` 下 `ScanPassiveRead` 返回空 `MoreData`**
   - TCP 断连时，仪器自动注销会话、停止物理扫描并回到 `Idle`；**不支持跨断连回取漏收光谱点**。
   - 断连重连后在 `GetSysState == Idle` 状态下调用 `ScanPassiveRead`，固件会持续返回 `MoreData (0 points)` 而非错误码。
   - **S1 约束**：
     - 恢复能力定级为 **`R1`（可查询当前设备状态，不支持原命令回执关联 R2、原数据回取 R3 或设备原生幂等 R4）**。
     - `Armed` 后断连且未获响应的操作必须严格标记为 `Unknown`，不得自动重扫；重连对账时若 `GetSysState == Idle` 且 `ScanPassiveRead` 返回空 `MoreData`，必须判定为无在途扫描/缓冲已空，严禁无限轮询。

5. **真实步进光栅离散波长坐标**
   - 仪器返回的是物理步进光栅实际步数反算的真实波长，相对名义 1 nm 网格存在约 `±0.012 nm` 离散偏差（实测步长 `0.977–1.017 nm`）。
   - **S1 约束**：必须原样持久化仪器返回的真实波长坐标，不得强行对齐或覆写为理论整数网格；探针与验收校验需区分模拟器的 `0.001 nm` 容差与真机的光栅步距容差（默认 `0.05 nm`）。

## 模拟器同步与剩余待验边界

- 已将上述 4 项真机协议/连接行为以可选剖面 `SimulatorHardwareProfile.Lambda35Peak_0_4_5_18`（CLI 参数 `--profile lambda35-0.4.5.18`）同步至 `FlowPilot.InstrumentSimulator`，并纳入 `FlowPilot.S0Probe.Tests` 全链路回归测试；默认剖面 `DeterministicDefault` 保持不变。
- **尚未覆盖的真机边界（后续切片补验）**：
  - `W3c`（可选迟到 Stop 断连隔离）尚未在真机开启 `--enable-w3c` 实测；
  - 同工作站两台同型号真机串行切换、真实附件（Linear Cell Changer / AutoSampler）尚未实测；
  - `DeviceHost` 本地调用前日志耐久性、IPC、PostgreSQL 事务门禁与文件持久化提交属于 S1 纵向切片验收范围。
