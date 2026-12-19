# D2 · Scan 扫描周期和光谱预览

[Flow Pilot #22](https://github.com/xuanye/flow-pilot/issues/22) · [D1 光学与采集配置](d1-scan-optics.md) · [固定参考 (Spectrum UV 95cca4f)](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658)

## 预估范围

- 设扫描次数为 N（1–999），单次扫描时间 T = |终点 − 起点| ÷ 实际速度（nm/min）× 60。Lambda 35 Peak 支持降序扫描，速度使用原生扫描速度码映射后的物理值，不直接使用速度码。
- 连续扫描总时间 N × T；定时扫描总时间为 (N − 1) × max(周期间隔（秒）, T) + T，不为最后一次添加等待。间隔不大于 T 时用“≥”标明下限并提醒，不阻止保存。估算不包含移位、光源切换等额外耗时，不是仪器调度。
- 次数和有效的间隔必须是合法数字；未完成的输入原样保留、撤销/重做，不转换成 0 或上一有效值入库。隐藏的无效间隔不序列化。范围、步长或速度不可用于估算时清除示意图、点数和时间；修正并经服务端复核后恢复。仅周期值非法时，仍可独立显示已经确认的单次时间和波长范围。
- 波长预览标为“示意光谱，非实测数据”，不表示实测、校正结果或存在基线资源。时间由现有方法校验端点按草稿的扫描设置计算；连续编辑时只应用最新返回值。发布后如无本地改动且发现远端有更新的草稿，加载它并重新预估，不使用发布前的异步结果。仅保存周期配置，重开时重算。
- 多周期 Scan 仅可保存草稿和估算，不能发布为可执行方法；没有修改设备调度、仪器命令、工作流或历史修订。不涉及样品行重复测量或平均、仪器校正和实际光谱处理。

## 验证

- `dotnet test tests/Methods.Tests/Methods.Tests.csproj`：49 通过，包括单次、连续、定时（短于、等于、长于单次）、分钟、边界、非有限值、降序和无效范围。
- 真实 PostgreSQL 17.12（临时回环实例）运行 `Host.FunctionalTests`，筛选 `MethodApiTests|MethodRevisionSelectionApiTests|OpenApi`：47 通过、0 跳过。实际保存重启、不保存派生值、多周期发布拒绝且既有修订与冻结采集内容不变。
- 真实 Server + PostgreSQL + Chromium：Lambda 365+ 的 200–400 nm、480 nm/min、1 nm 间隔为 25.0 s／201 点；3 次连续为 75.0 s；定时 10 s 或 25 s 显示 ≥75.0 s，40 s 为 105.0 s，1 min 为 145.0 s。核对保留原始输入、范围无效清空、实际重启后重算、发布拒绝。未启动 DeviceHost 或连接仪器。
- 同屏对照：两边均新建 Lambda 365+ 的 **Scan** 类型，1440×900、Light、Standard。`01-flow-single.png` ↔ `05-reference-single.png`；`02-flow-timed-145.png` ↔ `06-reference-timed-145.png`；`03-flow-half-range-paused.png` ↔ `07-reference-invalid-range.png`；`04-flow-reopened-recomputed.png` 是 Flow Pilot 重开后的独立证据。保留 Flow Pilot 工作台外壳；浏览器插件不可用，复用已有 Playwright 和 Chromium。
- 前端执行契约类型检查、TypeScript 检查和 Vitest 全量（33 文件，204 用例通过），新增覆盖半输入撤销/重做、旧的预览响应不能覆盖当前工作副本或 Issues。
- 独立审查补测：方法编辑器 12/12，覆盖发布刷新接纳新草稿后废弃旧预览，以及 JSON 指数记法在编辑器显示为等值普通小数；实际 PostgreSQL 复测 1/1，同一草稿的光学设置、样品模板、处理链与周期一起保存并重开校对。
