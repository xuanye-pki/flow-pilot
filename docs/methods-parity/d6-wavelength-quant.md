# D6 · 离散波长定量（Wavelength Quant）

[Flow Pilot #26](https://github.com/xuanye/flow-pilot/issues/26) · [固定 Spectrum UV 版本](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658)

- 沿用 D3 的离散波长表和精确小数文本：录入顺序保留，显式排序、上下移动、行内修改都保留原 UUID。相同显示数值也不替代行身份。
- 定量起点继续使用已有 `analyticalWavelengthId`；峰高/峰面积的结束点及启用的单/双点基线从实际离散波长列表选取 UUID。删除已绑定行立即形成可定位问题，禁止提交；可撤销删除或主动重选，未启用的旧绑定也必须主动清空或重绑，不按波长、位置或邻近值猜测。
- 旧草稿只有数值行和有效主 UUID 时可读取、改名、改绑，不自动补定量设置或校准；失效主 UUID 原样报告，需明确修复。升级后的 Server 补充浏览器精确文本，不改旧回执。若 Server 不提供足够的一致精确波长文本，编辑拒绝打开，不靠浏览器近似值重写。畸形且无法反序列化的外部记录不自动修复。
- 离散采集预览在波长列表合法时显示计划点数和单次参考耗时；固定版按 **1.5 s/点** 估算（`Protein_BCA_562` 的 562、650 nm 为 2 点、约 3.0 s）。[参考采集组件](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/sections/DataCollectionSection.tsx#L63-L76)仅作草稿估算；不读取、推算或配置设备驻留、周期和正式时序。非法或空波长表隐藏估算，计算不写入草稿。
- 校准复用 D5 的四种方式、响应 UUID、已知向量、R² 精确阈值与非正式预览；缺响应、重复水平、秩不足不生成虚构曲线。没有连续扫描参数回退，也不进入采集、正式发布或计算运行结果。
- 固定参考 `Protein_BCA_562` 在 Lambda 365+ 选择 562 nm 信号及 650 nm 单点基线；参考组件录入数值，DTO 仅标记 `sourceSetting.isWaveLength`，不能据此推断稳定绑定的旧迁移规则。Flow Pilot 空白稿需明确选定定量波长，不把与离散默认值冲突的参考数值映射到邻近点。本项不实现 `.wlmx` 导入、实际仪器峰/基线计算、派生制备浓度或正式校准资源。
