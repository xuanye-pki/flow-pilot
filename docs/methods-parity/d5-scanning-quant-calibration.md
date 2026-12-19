# D5 · 扫描定量校准草稿与曲线预览

[Flow Pilot #25](https://github.com/xuanye/flow-pilot/issues/25) · [固定 Spectrum UV 版本](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658)

- 「比尔定律定量」配置校准模型、重校准和阈值，「校准」编辑标准响应并看曲线。拟合式含多标准（线性、二次、三次、可选强制过零）及单标准（一个正浓度水平的全部参与行均须有响应，强制线性过零）；显式含非零因子与非零斜率/截距。选择模式不删除其他模式的已保存参数。
- 标准来源为现有样品模板的 `Standard` 行，响应/排除使用行 UUID，不根据名称、浓度或表格索引覆盖其他行。允许同一浓度的重复响应；矩阵秩不足无拟合。缺合法参与响应不写虚构数据、无拟合，但不阻挡保存不完整的草稿；不合法的活动输入按字段提示，阻挡写入。未启用的半输入仅保留在编辑会话。
- 线性/二次/三次拟合按固定参考 [methodCurves.ts](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/methodCurves.ts#L25-L99) 的缩放正交拟合，因子符合「浓度 = 响应 × 因子」。使用既有无写入的草稿校验接口计算预览，不持久化图点、系数、残差、R² 或任何正式结果。R² 低于阈值在预览提示；标准/质控容差、重校准与外推开关只保留配置，不在此预览中判定。
- 保存与重开保留可精确表示的校准数值文本以及曲线依据；计算预览使用有限双精度数。旧 Scanning Quant 草稿没有校准配置时仍可读写；打开默认预览不回写该配置。其他方法类型不产生 D5 配置。
- 已证范围：显式浓度、人工录入响应、数值对照与实际数据库/浏览器测试。固定参考的 [sampleTable.ts](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/sampleTable.ts) 还允许按样品制备公式派生浓度，当前 Flow Pilot 样品模板无这些制备字段，未宣称对齐；真机测量、权威曲线、签发、结果及后续 Spectrum UV 改动不在本项。
