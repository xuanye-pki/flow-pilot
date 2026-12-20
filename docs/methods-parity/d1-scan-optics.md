# D1 · Scan 光学与采集配置

[Flow Pilot #21](https://github.com/xuanye/flow-pilot/issues/21) · [A2 能力矩阵](a2-capability-matrix.md) · [固定参考 (Spectrum UV 95cca4f)](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658)

## 配置与执行分别判定

| 型号/状态 | 草稿配置 | 正式发布与采集 |
|---|---|---|
| Lambda 35 Peak，A 或 %T，不启用额外基线 | 使用现有 MP 参数和范围。默认 600→400 nm、1 nm、480 nm/min（码 7）、狭缝 2 nm、双灯 340 nm | 不变；发布仍验证完整采集条件并冻结现有协议与数据 |
| Lambda 35 Peak，%R/E1/E2 或请求额外基线 | 可编辑有效的离线工作副本 | 不可发布这份草稿；已发布旧修订保持原样 |
| Lambda 365+、Lambda 365 | 离线：200→400 nm、480 nm/min、1 nm、狭缝 1 nm、双灯 319.2 nm；速度选择联动离散步长 | 不可发布；不生成硬件命令或狭缝位置 |
| Lambda 45 | 同一界面，2 nm 固定狭缝；速度联动自由输入的步长范围 | 同上 |

三个参考型号通过 `GET /api/methods/capabilities/reference-scan?instrumentModel=…` 获取物理单位参数；服务端用同一张来源表验证速度、步长、狭缝和灯切换，起止必须递增，范围 190–1100 nm。MP 的参数承载类型与参考型分开，故不能用 `scanSpeedCode` 伪造其它型号配置。0026 只松开原草稿型号限制并限定两种配置形状，保留已发布修订的约束及数据。保存验证拒绝不兼容组合，不会写入新草稿版本。

单灯模式保留用户填入的原始数字但忽略切换点校验，有效切换点为 null。E1/E2 一次清除两项基线开关并禁用它们，切回不自动恢复。服务端拒绝绕过 UI 送入 E1/E2 同时启用基线的请求。基线开关只记录配置，不创建或宣称存在基线资源（#36）。扫描周期、正式校正实体及光谱预览不在本 Issue 内。

## 验证口径

- `Methods.Tests` 验证能力边界、错误形状、默认参数及既有原生扫描规则。
- 真 PostgreSQL 17.12（两个随机独立库、仅 IPv4 回环）运行 `MethodApiTests` 与 `PostgresMigrationTests`。验证三种参考型号持久化、失效组合不写新版本、原生 E1 不可发布、旧修订不变且切回 A 后恢复原生资格。
- 实际浏览器：方法库 → 新建 Lambda 365+ Scan → 1920 nm/min 自动修正 1→2 nm → 101 点；非法范围由校验跳转焦点、原输入保留、保存被拒；E2 清除基线，单灯保留 405.5 nm、131 点且有效切换值为 null。重新启动实际 Server，以新的 Chromium 会话从方法库打开并核对；发布按钮禁用，直调 API 同样拒绝。
- 在 1440×900、100% 缩放对照固定 Spectrum UV 的相同 **Scan** 类型、同型号、同速度和单灯能量状态。目标与参考都得到 101/131 点，且显示/保留相同原始值；目标 1280×800 另有截图。参考用英文和原应用窗格布局，Flow Pilot 保留自己的工作台外壳、中文及显式校验/发布。参考在单独的 Corrections 页展示基线；这里仅实现与纵坐标相关的开关互斥。截图：`01-reference-discrete-speed.png` ↔ `ref-01-discrete-speed.png`，`02-E2-single-lamp.png` ↔ `ref-02-E2-single-lamp.png`，`03-E2-single-lamp-1280.png`、`04-reopen-after-restart.png`。
- 浏览器插件不可用，使用参照仓库的既有 Playwright 与共享 Chromium；未增加应用依赖。没有连接真机。在当前执行环境，额外的 DeviceHost UDS 端到端用例被沙盒阻止打开监听套接字，未用它们宣称真机或模拟器采集已验证。

## 普通 Scan：采集页面分组

仅将普通 Scan 的现有输入重排为测量、采集、光源与灯切换、扫描周期四组；页首复用现有扫描估算，不增加计算、服务调用或设备动作。固定参照为 [Spectrum UV Data Collection](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/sections/DataCollectionSection.tsx)。现存 1440×900 同型号参照截图是 Scanning Quant，虽共用分组代码，但不作为普通 Scan 的同型像素验收。保留 Flow Pilot 的测量模式控件、基线控制、校验区和侧栏；不改变 Scanning Quant 或原生 Lambda 35 Peak 两端波长方向与发布限制。
