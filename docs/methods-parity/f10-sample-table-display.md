# F10 / #45 · 样品表显示配置（第一阶段）

基于 Spectrum UV 固定版本 [FormatTableWorkspace](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/FormatTableWorkspace.tsx#L34-L112)、[ColumnEditor](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/ColumnEditor.tsx#L111-L145) 和 [sampleTable](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/sampleTable.ts#L59-L83) 的样品列与格式行为。

- 从样品信息打开 **Format Table**；编辑中只投影当前方法的已有列和原始行，最多预览前 12 行。不制造结果列或示例数据。一次 Apply 进入方法工作副本历史，可整体撤销；Cancel 需确认放弃，未应用不写草稿。弹窗打开时沿用工作台现有快捷键隔离（该阶段不复刻参考的非模态全页切换）。
- 选项按稳定系统键或样品模板自定义列 UUID 记录。方法草稿和历史配置通过现有 JSON 版本机制保存，不迁移无配置的旧记录。样品名称、类型、定量浓度、必填列不可隐藏；配置不凭名称重建失效列。附件自带的条件列不参与排序或显隐配置。
- 自动保持原始显示；数字列按参考的 toFixed/toPrecision 仅改变可见投影。小数位数为 0–9，有效数字为 1–9。空值不替换为 0，编辑器仍读真实原字符串。AG Grid 的格式化导出关闭，剪贴板位置按可见列顺序，显式指向已隐藏列的表头会拒绝而不是落到另一列。现有报告、算法及正式数据不消费此配置。
- Server 拒绝未知/重复列、必填列隐藏、非数字列设精度和非法位数。删列、改数据类型或切换必填性等明确的模板编辑会让其已不适用的显示设置随同一次撤销记录调整，不改变任何其他列的格式。
- 参考工作区也包含样品结构重建、预处理/生成、收藏列及 Data Protection；本阶段不新增这些行为。其它真实表的显示配置和 [Output 的全局精度、插值选项](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/sections/SecondarySections.tsx#L192-L240) 不在此提交，不把显示配置接成科学插值。公式预览及运行采集均不能作为正式结果表或受保护字段的权威来源。

验证：Methods API 在 PostgreSQL 17.12 上校验/拒绝、另一个会话读回、原始字符串和 null 不变；浏览器按两种窗口宽度对比预览、无写入的取消阶段、撤销/重做、原值编辑、实际 Server 重启。现有 UI 没有样品表 CSV 下载入口；验证仅在测试浏览器里挂载 AG Grid 已安装的导出模块，核对实际网格能导出原始字符串，未新增产品功能。
