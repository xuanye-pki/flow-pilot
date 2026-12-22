# F7 · Equation 的离线数值预览

这是 [#42](https://github.com/xuanye/flow-pilot/issues/42) 的数值子集，参考 [Spectrum UV 固定版本的注册表与 Math 分支](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts)。函数目录保留 47 个名称，离线数值预览现可使用其中 28 个（equation-numeric-preview/4）；目录区分可用和不可用的签名。不是完整 #42 或 Equation Studio。

## 固定版函数与签名覆盖

固定版注册表和 [Flow Pilot 函数目录](../../src/Modules/FlowPilot.Modules.ScientificProcessing/Domain/NumericEquationCatalog.cs) 的函数名称一致：光谱 20、统计 6、数学与三角 21，共 47 个，与交接说明数量一致。下表列的是**可执行的临时签名**。列在目录里不代表其全部签名已实现。

| 类别 | 临时数值试算 | 临时单谱 CSV |
| --- | --- | --- |
| 光谱（20） | `Index`、`Yval`：数值序列和无量纲位置 | `Npts`、`Start`、`End`、`Interval`：单谱；`Index`、`Yval`：单谱和位置或波长；`Ymax`、`Ymin`、`XYmax`、`XYmin`、`RCoeff`：单谱，可选成对范围；`Area`、`MaxHt`：给定范围和零到两个锚点；`Height`：给定波长和零到两个锚点；`PeakX`、`Xval`、`YShift`、`Tcalc`、`Ri`、`MetaD`：下文限定签名 |
| 统计（6） | `Mean`、`SD`、`RMS`：单个标量或数值序列（SD 至少两项）；`Correl`、`Gradient`：两条无量纲数值序列 | `Mean`、`Trend`：单谱，可选成对范围；`SD`、`RMS`：整条单谱 |
| 数学与三角（21） | `Exp`、`Ln`、`Sqr`、`Sqrt`、`Sin`、`Sinh`、`Asin`、`Asinh`、`Cos`、`Cosh`、`Acos`、`Acosh`、`Tan`、`Tanh`、`Atan`、`Atanh`：单参数；`Log(x[, 底])`；`Atan2(y,x)`；`Pi()`；`Min`、`Max`：2–16 项 | 不支持 |

数值试算 28 个名称、单谱试算 24 个名称，两边重合 5 个（`Index`、`Yval`、`Mean`、`SD`、`RMS`）。例如 `Correl`、`Gradient` 不开放双光谱签名；单谱模式的 `MetaD` 不读仪器元数据，也不接受谱向量或对已存谱的标签绑定。离散波长优先与复合公式仅支持下文列明的临时单谱子集。

## 八类结果目标与 Pending

参考[固定版结果目标枚举](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/schemas/processingSchema.ts#L203-L213)和[目标推断](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L1224-L1367)。当前 [Flow Pilot 求值入口](../../src/Modules/FlowPilot.Modules.ScientificProcessing/Domain/NumericMethodEquation.cs) 返回下列临时分类，不写正式结果表。

| 固定版目标 | Flow Pilot 临时预览现状 |
| --- | --- |
| `Sample` / `Standard` | 对应域的非结果数值序列。 |
| `SampleResult` / `StandardResult` | 对应域且标为结果的数值序列。 |
| `SampleCustom` / `StandardCustom` | 对应域的标量；单谱 CSV 结果只进入 `SampleCustom`。 |
| `SampleReplicate` / `StandardReplicate` | 固定版可[推断重复样目标，但不支持该预览](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L1783-L1821)。当前公开输入只带样品 ID，未接入独立重复身份，不能用普通样品代替。 |
| `Pending` | 非结果表。解析失败、操作数未绑定或域冲突时，不能确定目标。目标 `Pending` 和响应状态分开：后者可为 `Pending`、`Invalid` 或 `Unsupported`，并带可定位的诊断。 |

现有数值序列按样品 ID 对齐、缺失项不补零并保留受限广播。固定版的谱向量、重复样身份、标签、广播和实测元数据仍需正式输入和跨端共享测试向量，不能用临时 CSV 的单谱结果代验。本节不代表 #42 整票验收。

## 数值入口的参数与错误

- 新增圆函数 Sin/Cos/Tan、反圆函数 Asin/Acos/Atan、双曲函数 Sinh/Cosh/Tanh、反双曲函数 Asinh/Acosh/Atanh，以及四象限 Atan2。角度一律为弧度，参数顺序为 Atan2(y, x)。这套预览把数学角度作为无量纲数，不做显式单位或角度换算。
- Asin/Acos 接受闭区间 [-1, 1]；Acosh 接受 ≥1；Atanh 接受开区间 (-1, 1)。非法域或溢出保留错误原因以及函数名称位置，不当成零，不和缺失样品混在一起。
- Atan2 沿用按稳定样品 ID 对齐、域校验和标量广播，缺失项不补零。正零和负零在负 X 轴导致不同结果，客户端仅在这个预览请求的已验证数值位置保留两者；公式和标签仍按普通 JSON 转义。预览值不会被保存。
- 数值签名 `Index([数值序列], 位置)` 和 `Yval([数值序列], 位置)` 共用一基位置规则，第二项必须是无量纲标量。固定版 [EQ-703](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/tests/processing.test.ts#L1639-L1697) 对 `[Factor.Sample]` 的第 1 项返回 6（SampleCustom）。从 1 开始，按参考版规则四舍五入（半值向正无穷舍入）；保留输入顺序和空值槽位，不使用样品 ID 的排序。选中缺失值时返回缺失并保留来源位置，选中值时原样保留该序列单位。本数值入口不支持光谱、标量作为第一个参数、按另一列逐行取位置等签名。
- Correl 和 Gradient 只接受两组明确输入的无量纲数值序列。按相同的样品 ID 配对后才忽略缺失项，至少保留两对；接受同一作用域或 All 与 Sample，不对 Blank、Control 或标量自动广播。Gradient 计算第二组在第一组上的最小二乘斜率；第一组有足够变化、第二组恒定时，斜率可以合法为 0。固定版分母不超过 10⁻¹² 时返回 0；本预览对这种未定义或近退化情况明确拒绝。先用原始值识别恒定项，再以首对值为基准计算偏移，避免大基数的舍入被误当成变化。Pearson 分母沿用先相乘再开方，只在该乘积溢出时改用分别开方再相乘；真正不可表示的中间结果仍报错。已通过有限性和未定义校验后，仅将 Pearson 的舍入结果限制在 [-1, 1]。光谱签名不开放。
- 本数值入口不开放光谱、谱向量、重复聚合、标签绑定和 MetaD；不调用设备、不作为正式结果，不修改 Workflow V1 的解释器、函数版本或精确 YVal。独立验证采用确定性数值向量和隔离 PostgreSQL/浏览器，不代表真机或算法责任人的验收。


## 单谱几何语义

不更改上述公开数值目录或 API。Scientific Processing 内部可用同一个受限解析器验证一个显式提供的原生 `Spectrum`（nm、A 或 %T）。本路径接受 `Npts([谱])`、`Start([谱])`、`End([谱])`、`Interval([谱])`、`Yval([谱], 波长)`、`Index([谱], 位置)` 或下述极值、面积、交点、高度、回归、局部均值和单谱统计调用，也可用下文限定的 `PeakX`、`Tcalc`、`Ri` 和 `MetaD`；组合求值限下文明确的单谱 CSV 子集，不接受谱向量或广播，不选择默认样品，也不加载或持久化数据。

- `Npts` 是无单位点数；`Start`、`End` 是原始存储顺序的首末坐标；`Interval` 是头两个点的绝对距离（nm），不是均值或扫描设置。保留计算精度；单点无法计算间距。空、超上限、非有限或不严格单调的谱明确拒绝。
- `Yval` 第二项是 nm 数值字面量，返回原生 A 或 %T，不按参考谱算术的五位精度舍入。按实际相邻坐标线性插值，可顺序或倒序、可非等间距。只在首末坐标绝对距离 ≤10⁻⁶ nm 内贴到端点（单点同样适用）；超出返回明确缺失，不做外推。不会从间距或扫描设置推断离散模式；临时 CSV 可按用户选择优先读离散记录点（见下文），正式 Wavelength Program/Quant 未接入此入口。此 CSV/单谱入口的 `Yval` 仍按实际波长查询，不采用普通数值预览的一基位置。二进制浮点舍入若把 ±10⁻⁶ nm 的比较边界推到实际容差之外，本预览会拒绝，不复刻固定版在该极窄边界上的外推；#40 参考谱算术和 Workflow V1 的正式 `YVal` 完全不变。
- `Index([谱], 位置)` 的第二项必须是有限、无单位的数值字面量。按[固定版单谱规则](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2846-L2861) 将位置舍入到最接近的整数（半值向正无穷舍入，从 1 开始），直接读取该行的原始 A 或 %T。按原始升序或降序读取，不排序、不插值；越界明确报错。只接受本次提供的单谱，不支持多个谱或逐行取位置。
- `Ymax` / `Ymin` 返回最大 / 最小纵坐标（原生 A 或 %T）；`XYmax` / `XYmin` 返回该点的原始波长（nm），不做峰拟合或插值。窗口参数须同时提供两项或不提供，可反向输入。只查找窗口内真实存储的点，边界容差为 10⁻⁶ nm，以实际浮点距离比较。无窗口依存储顺序，指定窗口依波长升序；相同纵坐标均保留先遇到的点，所以降序原谱在完整显式窗口中的并列位置可不同。空窗口、超界、缺少配对边界均给明确诊断。
- `Area([谱], 起点, 终点)` 可使用零基线，或追加一个 nm 锚点作常数基线、两个 nm 锚点作直线基线；按升序积分带符号的梯形（A·nm 或 %T·nm）。仅区间切割处在真实相邻点之间插值；实测点保持原值，接近外侧边界的窗口裁回真实支持范围，不使用区间外谱点来扩大面积，不外推。实际宽度为零或无有效宽度时拒绝；正宽度的区间即使不含原始点也可用两端插值积分。固定版使用近邻容差补边；此处主动使用实际剪裁端点与精确存储坐标，不复刻容差造成的额外面积或过窄窗丢失。一锚点或两锚点沿用[固定版基线规则](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2432-L2487)，两锚点必须相距超过 10⁻⁹ nm；锚点可以在积分窗外，但必须从当前光谱的实际范围内取值，不外推波形。只在计算基线值时延伸数学直线；面积有符号，不把负值当缺失。
- `Xval([谱], 纵坐标)` 或同时给两个窗口边界，默认按存储顺序（有窗口时按波长升序）找第一个相邻真实点的交点，输出 nm。纵坐标使用原生 A 或 %T，端点命中保留原始坐标；按固定版，|ΔY| < 10⁻¹² 的平台或近平台返回该对首点。窗口不补插值点；不足两点或无交点显式缺失，不设成零。当两端都给出时可附第 5 参数；有限字面量等于 1 时逆向寻找，其他值保持正向。第 6 参数没有已验证的含义，明确拒绝。
- `Height([谱], 波长)` 和 `MaxHt([谱], 起点, 终点)` 可带零、一个或两个 nm 基线锚点。零锚点返回原纵坐标；一个锚点减去常数基线；两个锚点用实测波形上插值得到的值确定直线，间距必须大于 10⁻⁹ nm。可以延伸基线直线，但不对波形外推；锚点缺失、越界、重合或计算非有限时明确报错。结果保留原生 A 或 %T（扣减后的 %T 为百分点），不会把有效负值或零当作缺失。指定窗口的 `MaxHt` 先从真实存储点中选原始纵坐标最大者（并列取波长较小者），再在该点扣基线，不求所有扣减后点的最大值。
- `Trend` / `RCoeff` 对一条明确的谱做波长 X 与原生纵坐标 Y 的线性回归。两端 nm 范围同时提供或都省略；只使用实际存储点，不插值或猜测间隔。`Trend` 输出最小二乘斜率（A/nm 或 %T/nm，后者按百分点），`RCoeff` 输出无单位带符号的 Pearson r，不是 R²。[固定版回归](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L1520-L1544)在接近退化时返回零；这里沿用现有配对数值回归的 10⁻¹² 阈值，对不可定义的斜率/相关明确报错。平坦曲线在 X 有足够变化时斜率为 0，相关仍不可定义。少于两点、越界或非有限运算报错，不回填零。
- `YShift([谱], 中心[, 窗宽])` 按[固定版](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2663-L2690)返回一个纵坐标值，不移动光谱。中心与窗宽是 nm 字面量，窗宽省略或为零时用与 `Yval` 相同的连续谱点查询；非零时取绝对窗宽，平均中心两侧窗内实际存储的点（A 或 %T），不插值、不做波长加权。空窗、超界和非有限结果会明确报错，不降级为单点查询。沿用现有窗口边界容差和不外推规则。
- `Mean([谱])` 可同时提供两个 nm 边界，使用窗内实际存储点的算术平均，不插值、不按波长间距加权。`SD([谱])` 和 `RMS([谱])` 仅接受整条谱；分别用 n−1 的样本标准差与平方均值的平方根，沿用[固定版的单谱统计](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2910-L2970)。三者返回原生 A 或 %T（%T 的标准差单位为百分点）。一个点可求 Mean 和 RMS，但不能求 SD；常量谱的 SD 精确为零。SD 和 RMS 在平方前缩放，保留可表示的微小结果；若非零结果小到无法表示则报错，不显示成零。超界、空窗、未定义或非有限运算明确报错。只统计当前谱上的点，不跨样品、不猜测离散模式，不更改普通数值预览的签名。
- `PeakX([谱][, 起点, 终点[, 阈值[, 选择标志]]])` 返回存储点的波长，不是局部峰检测。默认取最大纵坐标；固定版先用阈值筛选，无候选时退回原窗口。最大点不受这一步影响，当前只校验阈值字面量；标志为 1 时取原窗口最小点。未提供窗口时按存储顺序，显式窗口按升序；并列取先遇到的点。第六、七参数明确不支持。
- `Tcalc([谱], 波长一, 波长二, 折射率, 条纹数[, 入射角])` 输出薄膜厚度（µm）；`Ri([谱], 波长一, 波长二, 厚度, 条纹数[, 入射角])` 输出无量纲折射率。需绑定可用的单谱；两波长是不同的 nm 数值，入射角用度、默认 0。只计算明确给出的参数，不从谱中自动检测条纹。无效域、不可表示结果及第 7、8 参数明确诊断。参考[固定版公式](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2692-L2733)和[两条金标准](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/tests/processing.test.ts#L311-L312)。
- 五份 [wine-analysis](../../tests/fixtures/wine-analysis/README.md) 合成回放 CSV 的几何固定为 401 点、780→380 nm、间距 1 nm。另用[固定参考的独立 EQ-704 向量](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/tests/processing.test.ts#L1701-L1762)及非等距降序向量验证，不以重建数据作为实测验证。CSV 仅复制到测试输出目录。
- 调用方必须提供类型化数据和明确的谱名；对数据做结构校验不等于权属、来源或权限验证。正式结果、V1 及数据库均未接入；仅下文的临时 CSV UI 调用。后续开放历史谱前，仍须核实对象级读权限、固定来源身份和版本，且不可静默替换来源。


## 调用者提供的临时测试光谱

`POST /api/methods/equation-spectrum-preview` 明确计算调用者本次提供的测试数组。请求包括 `formula`、`operandName`、`yUnit`（仅 `A` / `%T`）和 `points`（数值 `x/y`）。X 固定 nm，点数 1–4000，坐标正而有限、严格升序或降序；不排序、不补值。请求体在 JSON 解析前限制为 256 KiB，不依赖客户端提供长度。操作数是 1–48 个可打印 ASCII 字符，不含方括号或首尾空格；公式不超过 512 个字符。

此入口仅派发上面列出的受限单谱函数及下述 `MetaD` 几何别名，复用现有公式状态、诊断位置、标量和单位，不更改数值函数目录。它不会查找已保存的谱、文件、样品、仪器或修订，不写入工作流及方法草稿；响应不缓存。格式错误返回 400，过大返回 413，不支持的 Content-Type 返回无正文的 415；公式与谱内容不适用时返回明确的未就绪结果，不返回编造的零。只提供允许提交到当前 Flow Pilot Server 的测试数据，不使用机密、客户或实测生产数据。

临时 CSV 的 `preferDiscreteWavelengths` 默认关闭；打开后，`Yval`、省略窗宽或窗宽为 0 的 `YShift` 优先读取 CSV 中 ≤0.5 nm 的最近记录点。等距时保留文件顺序先出现的记录，确切零值不当作缺失；没有这样的记录才沿用连续插值和边界规则。带窗口的 `YShift`、基线锚点及其他函数不改变。此选项只解释本次输入，不推断仪器模式，不保存；重新选择 CSV 会重置。


- `MetaD([Spectrum], "npts")`（无单位）、`"start"`、`"end"`、`"interval"`（nm）按[固定版](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2870-L2886)只读取这次提交的点，与对应的几何函数等价。第二项只接受直接提供的单引号或双引号字面量，忽略其大小写与两端空白；单点的间距不存在。不会读取光谱头、已存文件、狭缝、扫描速度、仪器或方法配置；其他键明确不可用，不当作零。

单谱 CSV 可组合上面已验证的单谱标量调用，不再只限 `Yval`、`Index`、`Area`。比如 `Ymax([Spectrum]) - Ymin([Spectrum])` 保留原生纵坐标单位，而 `(XYmax([Spectrum]) - XYmin([Spectrum])) / Interval([Spectrum])` 是无量纲的间距比。只允许 `+`、`-`、`*`、`/`，或包在 `Mean`、`SD`、`RMS` 中；`Mean([Spectrum])` 仍直接统计原始谱点，`Mean(标量式)` 只归约那个标量。各调用的参数、几何边界及单位规则不变。一个标量不会变成一组样品，`SD` 需要至少两个值。内层缺失值、越界或未知标签保留原始诊断；算式未成功时不推断组合单位，也不让后续操作掩盖先出现的错误。不同单位的加减不会隐式转换。本子集不支持动态波长、第二条谱、按样品汇总、已存谱或正式采集，`MetaD` 仍只能读点数据几何。

在「Processing → Equation → Preview a CSV spectrum」中，临时公式使用独立的 `[Spectrum]` 变量；也可用 `Mean("Spectrum")` 或 `MetaD('Spectrum', "start")`。引号内是本次请求中唯一谱的名称，大小写不敏感，空格按原样匹配；不查找同名已存谱，也不退回默认谱。标签不匹配时诊断定位到该字符串。这验证的是固定版的[引号标签求值](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L1822-L1831)，不包括样品标签和多谱绑定。支持 UTF-8 两列 CSV，第一列为 `wavelength_nm`，第二列为 `absorbance`、`absorbance_reconstructed` 或 `percent_transmittance`。文件名和原始文件不上传，仅在点击 Calculate 时以类型化点数组提交；切换方法或步骤后清空临时状态。多列文件不会自动选择列。

### 数值试算中的幂运算（#42）

「Preview numerical formula」支持无量纲的 `^`。运算顺序与固定参考的可执行表达式一致：`2^3^2 = 512`（从右结合），`-2^2 = 4`（一元正负号先结合）；要得到 `-4`，写 `-(2^2)`。只有有限、真实且无单位的操作数可参与；缺失行仍缺失，`0^0 = 1`，非法实数域或溢出按原公式 UTF-16 位置定位到 `^`，不补出零。既有输入、深度和节点上限不变。

此变化只涉及方法编辑器的临时数值试算。CSV 单谱、几何模式、工作流和正式结果均不开放该运算。实际 Browser/Server/PostgreSQL 17.12 在两个常用尺寸及新 Server 进程读回后验证：保留原始公式，临时试算输入不进草稿。

### 数值试算中的比较（#42）

临时数值 Formula 支持 `<`、`<=`、`>`、`>=`、`=` 和 `<>`。如 `[响应] >= [限值]`，两个输入必须同单位（或均无单位）；输出为无单位的 1（真）或 0（假）。没有隐式单位换算，数值字面量无单位。样品行沿用同一身份对齐，缺失或无效值不会变成 0。

按[固定参考](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L2013-L2043)，`=` 使用绝对差严格小于 10⁻⁹ 的规则，`<>` 是它的反面，其他关系运算保持直接比较；比较在算术之后计算，同级从左结合。不要用连写比较表示区间判定。本入口不支持条件格式、CSV 单谱公式或正式工作流计算。试算不会写入方法草稿或结果库。

### 数值试算中的逻辑（#42）

临时数值 Formula 支持忽略大小写的完整关键词 `And`、`Or`、`Not`。例如 `[响应] >= [下限] And [响应] <= [上限]`，先计算两项同单位比较，再组合无单位标志。逻辑操作数必须无单位：0（含负零）为假，其他有限数为真；结果始终是无单位的 0 或 1。

[固定参考](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L605-L645) 中比较先于 `And`，`And` 先于 `Or`；`Not` 像一元正负号一样先于幂，如需取反整个比较，请用 `Not ([值] > [阈值])`。两侧都要求有效，不短路；`0 And [缺失值]` 或 `1 Or [缺失值]` 都保留缺失诊断，不补出标志。此处没有逻辑符号别名、条件格式、CSV 单谱求值或正式计算。
