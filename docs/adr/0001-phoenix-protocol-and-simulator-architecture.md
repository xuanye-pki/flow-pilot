---
status: accepted
---

# 共享 Phoenix 协议层并重新设计双形态、全兼容仪器模拟器

为支撑 `FlowPilot.DeviceHost` 的仪器接入开发与自动化故障验证，我们不照搬 `UV-Touch/InstrumentControl/Simulator`（`Pomelo`）的既有代码，而是只复用其线协议规范，在 `flow-pilot` 中按现代 .NET 10 架构重新设计跨平台、零第三方网络框架依赖的协议层与虚拟仪器模拟器。

## 核心决策

1. **共享无状态协议层与 4 项目布局**
   - `src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol`：零第三方依赖的纯协议库（二进制帧 Codec、`PipeReader`/`IBufferWriter`、CRC16 与指令载荷契约），由未来 `FlowPilot.DeviceHost` 真机适配器与模拟器共同引用，杜绝双端协议漂移。
   - `tools/FlowPilot.InstrumentSimulator`：无全局静态状态的进程内可编程核心模拟器库（每连接独立 `PipeReader` 解码循环与下行 `Channel`）。
   - `tools/FlowPilot.InstrumentSimulator.Cli`：极薄的跨平台控制台宿主，供独立进程联调使用。
   - `tests/FlowPilot.InstrumentSimulator.Tests`：协议、并发隔离、扫描、自检、双附件与故障注入测试，接入 `FlowPilot.sln` 与 `scripts/check.sh`。
   - 扩展 `tests/ArchitectureTests/ModuleBoundaryTests.cs`，禁止 `FlowPilot.Server` 及 8 个业务模块引用 `FlowPilot.Integrations.PhoenixProtocol` 或 `FlowPilot.InstrumentSimulator*`。

2. **双附件支持与单机互斥约束**
   - 同时支持 **Linear Cell Changer**（主板 `0x80–0x83` 转发；未启用且 `ForceForward = false` 时还原真机静默无 Data 响应行为）与 **Legacy AutoSampler**（独立 TCP 端口 `\r` 文本协议，16 条指令与串行定时执行）。
   - 两者在同一台虚拟仪器实例上**互斥配置**（`None | LinearCellChanger | LegacyAutoSampler`），绝不同时启用；切换槽位或泵液进样后可按映射将对应 `ISpectrumSource` 绑定到主板当前光路。

3. **采集模式、自检兼容与分期交付**
   - 常规测量以 **Passive Scan**（`0x02/0x12+0x14`、`0x02/0x13+0x15`）为主，同时保留 **Active Scan**（`0x02/0x01`、`0x02/0x02`）及光学自检寻峰（`0x01/0x0B`、`0x01/0x09`）以兼容既有仪器完整工作流。
   - **阶段 1（初始化落盘）**：完成共享协议层、核心传输与状态机骨架、Passive/Active 扫描、开机自检与校准核心链路、双附件核心指令（含 AutoSampler 全部 16 条）、内存/CSV 光谱源、5 类故障注入原语及薄 CLI 与完整测试。
   - **阶段 2（增量补齐）**：补齐剩余诊断/维护指令（风扇/LED/SOM/NVRAM/温控/网络/固件烧录/振动保护等）以及清洗修复后的 `.sp`/`.asc` 文件加载器。

4. **对外线协议 100% 兼容前提下的 3 项内部缺陷修复**
   - **仪器级排他登录**：单台虚拟仪器全局至多 1 个已登录 **Exclusive Controller**（修复旧版挂在单条连接上的并发登录漏洞），以支撑 `FT-15` 排他测试。
   - **校准量纲与微步换算修复**：统一校准波长量纲与步数换算公式，修复旧版 `nm` 与 `0.01 nm` 混比导致多段校准失效的缺陷。
   - **优雅 `Reboot`**：回包后仅复位该虚拟仪器实例内存状态并断开当前会话，不再调用 `Environment.Exit(0)` 误杀宿主进程。

5. **确定性默认策略、内置峰形模型与故障注入控制面**
   - 默认关闭随机抖动（`JitterMode = None`，支持种子可控开启）、时间统一经 `TimeProvider` 驱动、默认纯内存不自动写盘（CLI 仅在显式 `--state-file` 时持久化跨平台快照）、`ISpectrumSource` 严格校验单位不静默猜测。
   - 开机自检能量曲线内置解析数学峰形模型（覆盖零级光、D2 656.1/486.0 nm、Hg 与池架对准），避免引入 `1.6 MB` 历史黑盒文本文件，同时允许外部文件覆盖。
   - 内建 5 类编程式故障注入原语（帧/ACK 干扰、Passive Scan 采样进度栅栏、强制中途断连、协议错误/忙态注入、附件异常注入），直接服务于 `FT-08/09/13/14/15/17` 验收门禁。

## Considered Options

- **直接复制并改造 `UV-Touch` 的 `Pomelo` 模拟器**：强耦合 `NetCoreServer`/`NLog`/Windows 专用 API，且存在多连接共享解码缓冲、无锁上帝状态类与测试腐化问题，与 `flow-pilot` 的 .NET 10 零警告、跨平台与确定性测试目标冲突。
- **仅实现 15～20 条最小测量指令子集**：无法覆盖开机光学自检及与既有仪器行为的完整对齐，已否决。

## Consequences

- **S0 真机核验已闭环（见 [ADR-0004](0004-s0-real-hardware-verification-lambda35-peak.md)）**：实体仪器（`Model=GA`、`SN=35PM26101201`、`FW=0.4.5.18`）W1–W5 全窗口实测已确认：TCP 断连后仪器自动中止扫描回 `Idle` 且清空缓冲（**Branch A**），`CancelStop` 后清空任务并返回 `CommandNotExecuted`，单 TCP 连接以 `0xF0/0xF1` + 主动踢断实施硬排他，`UserLogin(Logout)` 成功后主动关闭连接，且 `Idle` 下 `ScanPassiveRead` 返回空 `MoreData(0 points)`。上述真机行为已作为可选剖面 `SimulatorHardwareProfile.Lambda35Peak_0_4_5_18`（CLI `--profile lambda35-0.4.5.18`）同步至 `FlowPilot.InstrumentSimulator`，默认确定性剖面保持不变。
- **既有架构文档目录治理**：后续架构决策统一落盘在 `docs/adr/`，原有 `docs/architecture/` 目录暂时保留并在后期逐步删减收敛。
