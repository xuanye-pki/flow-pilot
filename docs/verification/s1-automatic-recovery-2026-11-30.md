# S1 自动恢复门禁验证记录（2026-11-30）

## 规则与实现范围

依据本次确认的规则：自动核验同一仪器、排他控制、Idle、旧许可失效、无未决物理命令，以及恢复数据交接完成；仅仍存在需要操作员处置的原操作或现场问题时要求人工确认。见 [ADR-0005](../adr/0005-s1-module-boundaries-persistence-and-sp-storage.md#2026-11-30-决策修订按恢复责任决定人工确认)。

Server/Host 重启、Host 代次变化和 gRPC 重连先撤销旧许可并对账，不单独创建人工确认要求。原扫描正常完成并可靠交接后可自动开放新的独立扫描。未确认 Unknown、本机 CLI 干预和存储故障的恢复责任继续保留；自动恢复不创建人工确认事实，不改变历史结果，不自动续扫或重扫。

测试改为使用生产 RuntimeGateDeviceHostObserver，删除了三份重复的观察器测试实现。对子进程测试增加 FLOWPILOT_TEST_DEVICEHOST_DLL 路径覆盖，使独立输出构建可运行自身的 DeviceHost 及配置。

## 环境与保留的验证资源

- 操作系统：Windows；.NET SDK 10.0.402。
- 设备边界：本地 InstrumentSimulator；未连接真实仪器。
- PostgreSQL：既有本机开发容器中的独立数据库 `flowpilot_gate_review_20261130_ae767b`；未使用应用数据库。
- 构建输出：`C:\Users\xuanye\AppData\Local\Temp\flowpilot-recovery-gates-20261130`。正在运行的应用占用原 bin DLL，故使用独立输出；未重启或停止用户应用。
- 临时构建目录及独立测试库均保留，未执行清理。
- 凭据从 PostgreSQL 容器环境变量读取并通过测试进程环境传入，未记录凭据值。

## 实际执行的验证命令与结果

所有命令从仓库根目录执行，以下为不含凭据初始化的实际命令。宿主测试设置了 FLOWPILOT_TEST_POSTGRES 指向上述独立数据库，以及 FLOWPILOT_TEST_DEVICEHOST_DLL 指向独立输出中的 DeviceHost DLL。

```powershell
dotnet restore FlowPilot.sln --artifacts-path C:\Users\xuanye\AppData\Local\Temp\flowpilot-recovery-gates-20261130 --ignore-failed-sources
dotnet build FlowPilot.sln --no-restore --artifacts-path C:\Users\xuanye\AppData\Local\Temp\flowpilot-recovery-gates-20261130
dotnet test tests/ArchitectureTests/ArchitectureTests.csproj --no-restore --artifacts-path C:\Users\xuanye\AppData\Local\Temp\flowpilot-recovery-gates-20261130
dotnet test tests/DeviceHost.Tests/DeviceHost.Tests.csproj --no-build --no-restore --artifacts-path C:\Users\xuanye\AppData\Local\Temp\flowpilot-recovery-gates-20261130 --logger 'console;verbosity=minimal'
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-build --no-restore --artifacts-path C:\Users\xuanye\AppData\Local\Temp\flowpilot-recovery-gates-20261130 --filter 'FullyQualifiedName~S1FaultGatesAndMultiProcessTests|FullyQualifiedName~HostRuntimeLockTests|FullyQualifiedName~S1EndToEndAcquisitionTests|FullyQualifiedName~SignalRHubIntegrationTests|FullyQualifiedName~SystemStatusAndSpRouteTests' --logger 'console;verbosity=minimal'
git diff --check
```

| 验证 | 结果 |
| --- | --- |
| 独立输出 restore | 成功 |
| 全解决方案 build | 成功，0 警告、0 错误 |
| ArchitectureTests | 24/24 通过 |
| DeviceHost.Tests | 76/76 通过 |
| 宿主恢复、采集、SignalR、状态及运行门禁测试 | 32/32 通过，实际连接独立 PostgreSQL |
| 补丁空白检查 | 通过；本新增记录另做无索引空白检查 |

覆盖空闲 Server 重启、Host 会话变化与历史 Unknown 一次确认后的重启、双流断连后原扫描正常收尾、积压可靠交接、真实子进程强杀、过期许可拒绝、型号及序列号不匹配拒绝自动放行，以及现场恢复标志不能被自动确认。

## 尚未执行

未执行真实仪器验收、目标 NTFS 断电耐久验证、浏览器界面验收；自动化测试和模拟器不证明这些路径已通过。未运行前端检查（无前端改动）、完整 Host.FunctionalTests 全部类别或全解测试；上列宿主过滤范围为实际执行范围。

## 变更文件

- [README.md](../../README.md)
- [docs/adr/0002-server-devicehost-ipc-journal-and-handoff.md](../../docs/adr/0002-server-devicehost-ipc-journal-and-handoff.md)
- [docs/adr/0003-single-instance-exclusivity-and-runtime-platform.md](../../docs/adr/0003-single-instance-exclusivity-and-runtime-platform.md)
- [docs/adr/0005-s1-module-boundaries-persistence-and-sp-storage.md](../../docs/adr/0005-s1-module-boundaries-persistence-and-sp-storage.md)
- [docs/architecture/00-first-release-baseline.md](../../docs/architecture/00-first-release-baseline.md)
- [docs/architecture/04-verification-and-release.md](../../docs/architecture/04-verification-and-release.md)
- [docs/verification/s1-manual-acceptance.md](../../docs/verification/s1-manual-acceptance.md)
- [src/Hosts/FlowPilot.DeviceHost/Grpc/DeviceHostDualStreamClient.cs](../../src/Hosts/FlowPilot.DeviceHost/Grpc/DeviceHostDualStreamClient.cs)
- [src/Hosts/FlowPilot.DeviceHost/Instrument/PhoenixResidentSession.cs](../../src/Hosts/FlowPilot.DeviceHost/Instrument/PhoenixResidentSession.cs)
- [src/Hosts/FlowPilot.DeviceHost/Program.cs](../../src/Hosts/FlowPilot.DeviceHost/Program.cs)
- [src/Hosts/FlowPilot.HostRuntime/RuntimeGateState.cs](../../src/Hosts/FlowPilot.HostRuntime/RuntimeGateState.cs)
- [src/Hosts/FlowPilot.Server.DeviceHostAdapter/DeviceHostBridgeCoordinator.cs](../../src/Hosts/FlowPilot.Server.DeviceHostAdapter/DeviceHostBridgeCoordinator.cs)
- [src/Hosts/FlowPilot.Server.Integration/InstrumentAcquisitionPortAdapter.cs](../../src/Hosts/FlowPilot.Server.Integration/InstrumentAcquisitionPortAdapter.cs)
- [src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj](../../src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj)
- [src/Hosts/FlowPilot.Server/Program.cs](../../src/Hosts/FlowPilot.Server/Program.cs)
- [src/Modules/FlowPilot.Modules.Instruments/Contracts/DeviceHostContracts.cs](../../src/Modules/FlowPilot.Modules.Instruments/Contracts/DeviceHostContracts.cs)
- [src/Modules/FlowPilot.Modules.Instruments/Domain/InstrumentGatePolicy.cs](../../src/Modules/FlowPilot.Modules.Instruments/Domain/InstrumentGatePolicy.cs)
- [src/Modules/FlowPilot.Modules.Instruments/Infrastructure/PostgresInstrumentRuntimeService.cs](../../src/Modules/FlowPilot.Modules.Instruments/Infrastructure/PostgresInstrumentRuntimeService.cs)
- [tests/DeviceHost.Tests/DualStreamGrpcIntegrationTests.cs](../../tests/DeviceHost.Tests/DualStreamGrpcIntegrationTests.cs)
- [tests/Host.FunctionalTests/HostRuntimeLockTests.cs](../../tests/Host.FunctionalTests/HostRuntimeLockTests.cs)
- [tests/Host.FunctionalTests/S1EndToEndAcquisitionTests.cs](../../tests/Host.FunctionalTests/S1EndToEndAcquisitionTests.cs)
- [tests/Host.FunctionalTests/S1FaultGatesAndMultiProcessTests.cs](../../tests/Host.FunctionalTests/S1FaultGatesAndMultiProcessTests.cs)
- [tests/Host.FunctionalTests/SignalRHubIntegrationTests.cs](../../tests/Host.FunctionalTests/SignalRHubIntegrationTests.cs)
- 本验证记录。
