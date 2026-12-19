# A2 · 六种方法 × 四种型号与附件能力基准（#7）

- **参考**：[Spectrum UV 固定提交 `95cca4f`](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658)，离线 Vite 应用。本记录把能操作的原型行为与设备能力分开；参考仓库不是生产设备能力目录。
- **目标**：[Flow Pilot `3442d32`](https://github.com/xuanye/flow-pilot/tree/3442d32433fbdfb02f38afaf978a9f0cc6b78018)（[交接计划](../spectrum-uv-methods-handoff.md) 名义基线为 `7e3517d`；本页以已同步的当前目标为准）。这是现状证据，不是新模型定义，也不授权启用真机功能。
- **归属**：A2 提供本页与复现记录，独立 Review 由 #5 集成负责人签收；离线创建设计由 Methods/前端维护；设备实测和能力来源由 Instrument/DeviceHost 负责人签收；科学算法、校正、曲线由 Scientific Processing 负责人签收。未指派具体人名，避免将未知项当成已确认能力。

## 1. 24 组：离线配置、Server 与真机三栏口径

每格依次为 **参考 Blank 创建 / 当前 Flow Pilot Server（指定型号的业务配置）/ 真机证据**。

- **开**：参考 UI 可以建一个本地草稿并进入类型专用编辑页，不代表参考值均合法、可持久化或可执行。**禁**：参考 Blank 入口禁用。
- **原生 Scan**：目标 Server 具备 Lambda 35 Peak 的扫描配置、校验及 `MpWavelengthScan` 路径；当前请求并无每个方法的机型字段，35 Peak 是服务端唯一隐式目标。**仅标签**：Server 接受该旧标签，但仍存相同扫描参数、相同 acquisition type，不是这类方法的配置或执行能力。**无**：目标没有该类型/型号的配置支撑或能力契约。
- **历史 Scan**：目标仓库有特定 Lambda 35 Peak 固件/扫描参数的前次真机记录；本轮未重跑，不覆盖不同波长方向、纵坐标、灯组合、全部速度/狭缝、附件或正式工作流。**未知**：未获对应真机证据，不许可派发。**禁执行**：明确不支持，即使有旧草稿也必须阻拦。

| 方法 | Lambda 365+ | Lambda 365 | Lambda 35 Peak | Lambda 45 |
|---|---|---|---|---|
| `Scan` | 开 / 无 / 未知 | 开 / 无 / 未知 | 开 / 原生 Scan / 历史 Scan | 开 / 无 / 未知 |
| `ScanningQuant` | 开 / 无 / 未知 | 开 / 无 / 未知 | 开 / 仅标签 / 未知 | 开 / 无 / 未知 |
| `WavelengthProgram` | 开 / 无 / 未知 | 开 / 无 / 未知 | 开 / 仅标签 / 未知 | 开 / 无 / 未知 |
| `WavelengthQuant` | 开 / 无 / 未知 | 开 / 无 / 未知 | 开 / 仅标签 / 未知 | 开 / 无 / 未知 |
| `TimeDrive` | 开 / 无 / 未知 | 开 / 无 / 未知 | 开 / 仅标签（旧名 `Timedrive`）/ 未知 | 开 / 无 / 未知 |
| `ThermalDenaturation` | 开 / 无 / 未知 | 开 / 无 / 未知 | **禁 / 无 / 禁执行** | 开 / 无 / 未知 |

**可定位依据**

- 参考：[类型、型号与约束表](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/schemas/methodSchema.ts#L296-L374)、[新建窗口型号/方法卡片](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/dialogs/NewMethodDialog.tsx#L261-L306)、[切换到 35 Peak 自动把已选热变性改为 Scan](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/dialogs/NewMethodDialog.tsx#L92-L97)、[`createBlankMethod` 本地建草稿](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/store/slices/documentSlice.ts#L172-L195)。默认窗口初次选择 365+ / Scanning Quant；型号切换不意味着硬件在线。35 Peak 在参考配置表不提供温控 Peltier，因此禁热变性；固定版卡片禁点，但 About-tooltip 仅是通用方法说明，明确不可用原因是目标应补齐的可用性要求。直接构建/验证参考记录可绕过 **UI 层** 的组合校验是功能差异，不表示该组合可用；目标必须由 Server 拒绝。
- 目标：[API 仅公开 `/api/methods/capabilities/lambda35-peak`](https://github.com/xuanye/flow-pilot/blob/3442d32/src/Hosts/FlowPilot.Server/Endpoints/MethodEndpoints.cs#L12-L18)、[方法请求结构](https://github.com/xuanye/flow-pilot/blob/3442d32/src/Modules/FlowPilot.Modules.Methods/Contracts/WavelengthScanMethodContracts.cs#L101-L119)、[标签白名单](https://github.com/xuanye/flow-pilot/blob/3442d32/src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresWavelengthScanMethods.cs#L232-L244)、[一律写入扫描 acquisition type 与参数](https://github.com/xuanye/flow-pilot/blob/3442d32/src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresWavelengthScanMethods.cs#L291-L302)。当前 [设备兼容检查](https://github.com/xuanye/flow-pilot/blob/3442d32/src/Hosts/FlowPilot.Server/Endpoints/AcquisitionEndpoints.cs#L1124-L1145) 比较 `AcquisitionType`，并用扫描字段校验，未比较方法类型。不能把四种占位标签的历史发布、扫描或 Mock 测试当成原生支持。#9、#12、#50 必须用明确的类型与设备/附件证据控制运行资格；不支持类型在 DeviceHost 前拒绝，禁止降级为 Scan。
- 真机：[ADR-0004](../adr/0004-s0-real-hardware-verification-lambda35-peak.md) W1 确认 FW 0.4.5.18、480 nm/min、600→400 nm、1 nm、201/201 点；W2–W5 为连线、停止及读谱等协议记录。真机附件明确为未核验。其他三型号及所有额外方法本轮无真机或 SDK 验收证明。模拟器能配置同名 profile，不等同设备支持。

## 2. 参考采集、分析默认值与校验

默认值以 [Blank 实际种子](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/store/seeds/methodSeeds.ts#L248-L373) 为准，不以打开应用后默认焦点的示例方法或从部分 HTTP DTO 回退的值替代。下表的数值是 **参考预设**，不是设备验证范围。

| 方法 | 初始采集与单位 | 专项校验、可用性及预览 |
|---|---|---|
| Scan | 200→400 nm、480 nm/min、1.0 nm；起始值必须小于终止值 | 190～1100 nm（两端）；扫描估计点数 `floor((end-start)/interval + 1e-9)+1`；单次时间 `60×跨度/速度`；非法范围暂停预览。没有 Beer’s Law / Calibration。 |
| Scanning Quant | 与 Scan 同；默认分析物 dsDNA、ng/µL，Peak Height 255–265 nm，双点基线 230/320 nm | Beer’s Law Quant + Calibration。当前参考 quant validator 只做全局 190～1100 nm 等校验，不联动扫描范围；#24 目标应在缩小范围时保留失效输入、阻止提交。 |
| Wavelength Program | 默认有序数组 [260, 280, 320] nm；无扫描速度和连续采点间隔 | 支持逗号（含中文逗号）/空白批量添加；一项非法整批不改；删除单点；至少一项。**参考添加会升序排序并去重**，不是按输入顺序，也没有稳定的逐行点 ID；目标 #5、#23 保序与点 ID 属显式差异，不能照搬排序代码。 |
| Wavelength Quant | 默认 [260, 280, 320] nm；Beer’s Law 与 Calibration 默认分析参数同 Scanning Quant | 参考复用数值控件，DTO 仅标注 `sourceSetting.isWaveLength`，数值不绑定任何离散点 ID；响应以样品 ID 手填。#26 需稳定点引用，不允许删点后留下错误关联；校验/重开不得退化成扫描。 |
| Time Drive | 单波长 340 nm；600 s、采样间隔 10 s、响应 0.5 s，默认 61 点；默认 Slope，0–60 s；Endpoint Automatic 及手工端点 60 s | 切换 s/min/h 只改变显示，内部保持秒；间隔 35 Peak 为 0.05–60 s，其余 1–100 s；响应 >0 且不超过有效间隔；点数 3–59,990（`floor(duration/interval + 1e-9)+1`）。Slope 区间与启用的基线区间有序且不超时长，手工终点为 [0, duration]。辅助计算默认关闭；启用酶活性时因子 0.000001–100000，需名称/单位；底物计算需名称/单位、分子量 1–10,000,000 g/mol、光程 0.1–100 cm、消光系数 >0 且 ≤1,000,000 L/(mmol·cm)。默认分别 Enzyme/U/L、Substrate/mg/L，数值均 1。 |
| Thermal Denaturation | 初始 [260] nm；Peltier 默认开启（存在该附件能力的型号），单 Ramp 25→95 °C、步长 1 °C、容差 0.2 °C、速率 1 °C/min、等待/保持 0 min、1 周期 | 起止各 −5～100 °C，升温和降温都可；步长 >0 且不超过绝对跨度，容差 0.1–2 °C 且必须小于步长；速率 >0～100 °C/min，等待/保持各 0–60 min，周期整数 1–100。新增阶段默认互换上一阶段起终点；不可删除最后阶段；预览同时计前一温度到当前起点、等待、变温、保持并按阶段周期累加。35 Peak 禁用；365+/365 与 45 的离线可建不能证明实际 Ramp 下发可用。 |

**公共采集与输出。** 默认纵坐标 A，参考 UI 提供 A、%T、%R、E1（样品能量）、E2（参考能量）。切换到 E1/E2 时清空两种基线选项并禁用 Corrections，切回不自动恢复；参考记录校验不会阻拦 DTO/程序直接带入能量与旧基线标志，目标写入必须另设一致性校验。UV/VIS 默认双开，切换点 319.2 nm、290～370 nm，非双灯时该字段不参与编辑/专属校验；参考 UI 可以两灯都关，硬件能力不能由这点推导。Correction 默认 Always at Task Start、100%T/0A 开、0%T dark 关、8 h 有效；输出默认 `Standard_Quant_Report_v2`、When Task Completed、Print to Database 开、Decimal 4 位、SigFigs 4 及线性插值开。模板/校正资源实际所有者另见 #8、#36、#44，不把固定名称视为受管资源。

**周期。** 除 Time Drive/热变性之外，初始 1、ASAP、10 s；计数整数 1～999，多次且 Timed 时域值 ≥1 s/min（以当前单位作为输入），预估 `(N−1)×max(周期, 单次耗时)+单次耗时`；周期不大于单次时显示下界和提示。离散模式的 1.5 s/点是参考估算，不是设备驻留/调度规范。起止/步长错误时不显示虚假图；时间模式错误见时间预览和计数门禁（需以各字段实际 UI/校验为准）。

**型号的光学输入。** 365+/365 狭缝 [0.5, 1, 2, 5, 20] nm；步长是速度对应的离散集合（120：[0.1,0.2,0.5,1]；240：[0.2,0.5,1,2]；480：[0.5,1,2,5]；960：[1,2,5]；1920：[2,5] nm）。35 Peak 狭缝 [0.5,1,2,4]；45 固定 2 nm。后两型在参考的输入式步长最小值按速度 120/240/480/960 nm/min 分别 0.1/0.2/0.5/1 nm，最大均 10 nm。初始狭缝 1 nm（45 为 2 nm）。切换速度只在步长不再合规时修正到新最小值，并可一次撤销。参考在控件选择值与 `validateMethodRecord` 的检查范围并不完全一致，例如无独立的合法速度码白名单校验，且狭缝规则只是 >0，不能直接当成 API 白名单。

**不要混用 35 Peak 的两个值域。** [目标 Server 现行扫描契约](https://github.com/xuanye/flow-pilot/blob/3442d32/src/Modules/FlowPilot.Modules.Methods/Domain/MpWavelengthScanMethodRules.cs#L10-L77) 默认 600→400 nm、1 nm、480 nm/min（码 7）、2 nm、A、双灯及 340 nm；范围 190–1100 nm，起止允许任一方向但不可相等、最多 2 位小数、最多 100,000 点；速度码 0–10 对应 7.5/15/30/60/120/240/300/480/960/1920/2880 nm/min，步长下限依次 0.05/0.05/0.05/0.05/0.05/0.05/0.1/0.2/0.4/0.8/1.2 nm，上限均 10；灯切换只在双灯有效，整数 280–450 nm；至少一灯，发布只支持 A/%T。缺证据的另外三型不继承这套硬件范围。#9/#21 可分别保留**离线预设**和**执行能力**，但不能凭原型缩小或扩充真机准入；在产品和设备负责人签收前，要把差异明示为未决。

**定量分析与曲线。** 两 Quant 类型共用组件。单位候选 ng/µL、mg/mL、µg/mL、mg/L、mol/L、ppm、%；Wavelength/Pk Height/Pk Area 控制是否启用信号终点；None/1-point/2-point 控制基线点。Multi-Standard 默认 Linear（也支持 Quadratic/Cubic），默认不强制过零；Single-Standard 按选中的非零浓度级别拟合并过零；Factor 默认 50、不能为 0；Slope/Intercept 默认 1/0，斜率不能为 0。默认强制重校 7 天（1～365），R²≥0.995、标准和控制样容差 ±5/±10%，不外推。响应为空时没有虚构值，需补所选浓度组全部响应；排除行不参与；重复浓度并不天然非法（有足够独立点时允许同一浓度有多个响应），秩不足或点数不足无拟合，UI 显示提示。R² 低于阈值仅在参考预览着色，不等同于 Server 发布/实际执行门槛。全新从参考 DTO 反序列化时 `standardLevel` 和 `responses` 只从既有本地记录继承，否则消失；#25/#37 必须覆盖重开而不是仅测内存切换，且正式结果不能来自该预览。

源码：[`methodSchema.ts` 采集/定量/时间/Ramp](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/schemas/methodSchema.ts#L60-L106)，[周期、时间点数与温度范围](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/schemas/methodSchema.ts#L141-L195)，[跨字段校验](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/schemas/methodSchema.ts#L569-L704)，[批量波长及单次估计](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/workbench/sections/DataCollectionSection.tsx#L58-L91)，[速度/狭缝调整](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/workbench/sections/DataCollectionSection.tsx#L224-L335)，[Rate 控件和单位](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/workbench/sections/TimeDriveSection.tsx#L28-L89)，[Ramp/Calibration 界面](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/workbench/sections/CurveSections.tsx#L11-L111)，[拟合及 Ramp 预览](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/utils/methodCurves.ts#L6-L99)，[定量控件](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/workbench/sections/BeerLawQuantSection.tsx#L17-L218)，[DTO 采集分支](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/adapters/methodAdapter.ts#L892-L943)、[DTO 标准级别/响应恢复](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/adapters/methodAdapter.ts#L1273-L1304)。

### 处理链按类型出现，不推导正式可执行性

| 方法 | 参考页面标签 → 数据链 | 默认含步骤（开/关） | 允许插入 |
|---|---|---|---|
| Scan | Processing → pre | Smooth（Savitzky–Golay, width 9）、PeakTable 开；默认 5 个峰/A 门槛 0.15、%T 门槛 1 | 全部 10 |
| Scanning Quant | Pre-Processing → pre；Post-Processing → post | pre: Smooth 开、Derivative（1 阶，9）关；post: 方程 A260/A280 开 | pre: Equation, Arithmetic, ConvertY, Derivative, Difference, Normalize, Smooth；post: Equation |
| Wavelength Program | Processing → pre | 方程 A260/A280 开 | Equation |
| Wavelength Quant | Processing → **post**（无 pre） | 方程 A562−A650 开 | Equation |
| Time Drive | Processing → pre；Post-Processing → post | pre: Smooth 开；post 空 | pre 除 Difference 外全部；post: Equation |
| Thermal Denaturation | Processing → pre | Smooth、Derivative（1 阶，9）开 | 除 ConvertX 外全部 |

全 10 步为 Smooth、Derivative、Normalize、Arithmetic、Difference、ConvertX、ConvertY、Interpolate、PeakTable、Equation；同链最多一个 Peak Table，禁用步骤不运行也跳过运行参数校验。Blank Wavelength Quant 的示例 Equation 引用的 562/650 nm 与默认 [260, 280, 320] 不同；这是应由产品/科学负责人明确选择修改预设还是提示缺数据的差异，不能为缺失输入编值。处理链归 #38–#43，持久化应保留 ID、顺序和启停状态，正式执行必须独立认证。依据：[步骤注册表](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/utils/processingChain.ts#L48-L59)、[类型、标签和允许步骤](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/utils/processingChain.ts#L469-L507)、[启停/峰表校验](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/utils/processingChain.ts#L1896-L1932)、[实际默认链](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/store/seeds/methodSeeds.ts#L79-L245)。

## 3. 附件能力与相互约束

以下全是**参考方法编辑器能力**，非服务端/真机。Flow Pilot 的旧扫描方法配置无附件字段，也未因此获得附件、托盘、位置和温控的执行能力；历史 ADR 不升级能力等级。

| 参考型号 | Cell Changer（样品位 + 1） | Peltier | AutoSampler | Sipper | 独立判断的 Sipper Pump Speed | Magnetic Stirrer |
|---|---|---|---|---|---|---|
| Lambda 365+ | 5+1、8+1；PTCK 时 1+1、6+1 | PTCK | S23/S25 | 有 | 可编辑，0.01–100 rpm | 有 |
| Lambda 365 | 5+1、8+1；PTCK 时 1+1、6+1 | PTCK | S23/S25 | 有 | 可编辑，0.01–100 rpm | 无 |
| Lambda 35 Peak | 固定 8+1 | 无 | S23/S25 | 无 | 无 | 无 |
| Lambda 45 | 5+1、6+1、8+1、9+1、13+1 | Routine | S23/S25 | 有 | 无控件、不参加有效项校验 | 无 |

1. **Cell Changer**：默认开、8+1、全部样品位置、Every Cell Autozero；Fixed Cell 默认 1，允许选物理存在但未作为活动样品位的池。活动位置不能为空、不能重复/越界；UI 阻止关最后一项。位置/型号变化自动更新 Pending 行的有效位，测完行不改。PTCK 激活要求池架，切到 1+1（允许 6+1）；关闭链路回到普通型号并清除失效临时错误，Undo 可同步恢复开关、配置与样品列。Routine 控温不联动池架种类。
2. **PTCK**：默认目标 25 °C，允许 −5～100 °C；容差初始 0.5 °C、>0～2 °C；默认 Block，Monitor 也可选 Probe 1/2；Display Channels 可独立勾 Block/Probe 1/Probe 2/Predicted。Predicted 开后 Monitor 禁用，校正默认 30→90 °C、5 °C 步长、0.5 °C 容差、Probe 1；跨度必须正且步长 ≤跨度。开启 Precise 后才校验速率 ≥0（默认 5 °C/min）及等待/保持 0–1000 min（默认 10/3）。**Routine**：Temperature Control 默认为开，External Probe 默认关；控制开启才校验温度及添加样品 Target Temperature (°C)；仅外置探头不代表能做 PTCK 校正/Ramp。实测探头/校正曲线仍属 #8、#33。
3. **S23/S25 与 Autozero**：AutoSampler 默认关，计划启用时参考默认 S23 × 60、Autozero 位 1、深度 130 mm。S23 托盘 21/60/90/96，S25 21/60/90；深度 0–152 mm；切换型号保留兼容托盘，否则把托盘改成该型号第一个已知数量（21）并重新核对零位、归位。零位不进 Pending 行样品位；Return 保留 Original 或允许其他样品位，切 Flush 必需时先确认，再设 Rinse Port。Fill/Flush-or-Return/Delay 默认各 2 s，各允许 0–9999 s。方法面板仅 S23/S25，不从 LocalTrayHardwareService 的 S10、坐标预设或自定义 JSON import 推导可执行能力；这些本地服务模拟布局和文件解析，没有硬件身份或正式托盘映射。
4. **Sipper / pump / stirrer**：Sipper 独立开关默认关，Flush 默认开，Fill/Flush-or-Return/Delay 各 2 s、0～9999 s；可 Prompt Before Flushing，默认关。Pump Speed 是 Sipper 的**单独型号能力**（默认 100 rpm），不能从 Sipper、AutoSampler 或托盘能力推导，也不是该参考面板的独立配件开关；若需求指独立外设，应由硬件负责人给出契约。45 可配置 Sipper 却无可编辑泵速；参考 DTO 仍写出 `pumpSpeed`，因此 wire 字段存在不等于启用实机泵。Stirrer 默认关，365+ 才有，档位 Stop/Low/Medium/High，默认 High。
5. **互斥差异**：固定参考同时允许 Cell Changer、AutoSampler 与 Sipper 的组合并按开关挂动态列，未对 Linear Cell Changer + AutoSampler 报错；[#34](https://github.com/xuanye/flow-pilot/issues/34) 明确要求拒绝该并用，这是目标验收约束，不是参考行为。其余型号/附件不能从这条顺推普遍互斥；在未知组合上提示实际能力未知，不下发设备指令。附件关闭后仅有效控件参与验证，持久化 unmounted 设置与生效设置如何区分，需 #32–#35 与 #9 共用契约，禁止跨范围静默复用。

源码：[附件能力、默认与范围](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/utils/accessories.ts#L4-L112)，[动态列、联动及 Pending 行](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/utils/accessories.ts#L115-L227)，[UI 的分支及实际单位](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/components/workbench/sections/AccessoriesSection.tsx#L115-L274)，[DTO 的协议字段](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/adapters/methodAdapter.ts#L362-L472)，[未接入面板的本地托盘服务](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/services/local/localHardwareServices.ts#L48-L145)，[参考服务配置始终使用本地 telemetry/tray](https://github.com/xuanye/spectrum-uv/blob/95cca4f/src/services/registry.ts#L13-L48)。

## 4. 复现、证据与剩余门槛

参考有锁依赖：Node 24.24.0、pnpm 11.25.0、Vitest 5.1.2、Playwright 1.66.0、Linux Chromium 148。按固定提交对象下载，关键文件比对 Git blob，不读 `HANDOFF.md` 的历史通过数作为本次证据。

```sh
pnpm install --frozen-lockfile
pnpm exec vitest run tests/methodTypes.test.ts tests/accessories.test.ts tests/dtoAdapters.test.ts tests/processing.test.ts
pnpm exec playwright test tests/methodTypes.e2e.ts tests/accessories.e2e.ts tests/dataCollection.e2e.ts
```

- 上述四个 Vitest 套件本次 **75/75**；覆盖扫描点数、非法预览、周期（含 3×40 s/25 s）、与速度复联动、时间换单位及边界、温度处理、缺响应/重复水平/不足点、PTCK 及样品联动、DTO 和处理链。
- 额外 **6/6** 反向 Vitest 探针：两 Quant 输入越出实际采集时仍无定量错误；通过构造记录验证热变性限制仅在参考 Blank，并未进入类型校验；两灯关/能量与陈旧基线组合不会被参考 `validateMethodRecord` 挡住；45 的不可编辑泵速仍被序列化；断开旧对象后重新反序列化丢校准标准级别和响应。**这 6 个通过记录差异，不把差异当合规。**
- Chromium 全量 **57/57**（33 个固定版 E2E + 24 个本次矩阵用例；其中 9 个固定版 E2E 直接覆盖方法类型、附件与采集）。矩阵复现：Methods → New Method → 选择型号 → 逐一选 6 张方法卡 → Create Method → 核对专用页；23 组创建离线草稿，1 组 35 Peak/热变性禁用。环境 Viewport 1440×900、DPR=1，离线/Local Services，非实际 Server。全量含 AG Grid/ECharts 非阻塞警告。
- 两个浏览器取证点也已复测：先选 Thermal Denaturation 再切 35 Peak，自动选回 Scan；Wavelength Program 在 [260, 280, 320] 上粘贴 `635, 232, 635` 后得到 [232, 260, 280, 320, 635]，证实升序去重与目标需求不同。截图和复现探针随审查证据保留。

| 仍需验证的目标证据 | 验收负责/相关 Issue | 缺证据时的安全默认 |
|---|---|---|
| Server：24 组合验证、非默认配置首存/重开、完整单位和稳定点/响应、保存与执行资格分开 | Methods，#9、#10、#21–#28、#51 | 只让来源明确的配置离线可编辑；组合、参数错误走明确拒绝；不推断可执行 |
| 精确门槛：35 Peak 纵坐标/灯/方向分歧；另外三型真实设备范围、附件组合、S23/S25 真实布局/探头限制、独立泵和 Ramp 能力 | Instrument/DeviceHost，#21、#27、#28、#32–#35、#50 | 设备能力未知即阻止执行；兼容说明给出来源和条件 |
| 运行证据：非 Scan 标签不可落进普通 Scan、发布后固定修订不漂移、全程零错误指令断言 | Methods/Workflow/DeviceHost，#12、#50、#51 | 仅接受协议/设备筛选和领域配置严格匹配的方案 |
| 曲线/Rate/Ramp 与处理的已知向量、真实资源、版本与容差 | Scientific Processing 和资源所有者，#8、#25、#27、#28、#36–#43 | 参考图表标明预览，未验证算法/资源不得生成正式结果 |

A2 的冻结内容为参考的可复现矩阵及已知差异。这个冻结不代表目标的 24 组已接入，也不替代真机/Server 测试、资源所有者签收或最终 #51 独立验收。
