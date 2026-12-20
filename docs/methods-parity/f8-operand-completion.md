# F8 · Equation Formula 输入名补全

这是 [#43](https://github.com/xuanye/flow-pilot/issues/43) 的一个独立交互切片，不是完整 Equation Studio。参考固定版本的 [Equation 键盘处理](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/processing/EquationEditor.tsx#L571-L600) 与 [括号内查找及替换](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L1103-L1150)。

- 在数值 Formula 中键入 `[` 后成对插入括号。建议只取当前步骤已声明且可引用的输入名，不区分大小写，支持中间字符匹配。用方向键选择，按 Tab 或 Enter 补全当前括号标记，光标留在补全项后。无匹配时不截获 Tab；Escape 只隐藏建议，不还原用户已编辑的内容。
- 输入法组合键、修饰键组合、Shift+Tab 和 Shift+方向键选区 维持原有行为。键盘焦点始终在 Formula；列表通过可访问名称、活动项和选中态提供反馈。
- 切换步骤、工作台文档，或离开 Formula 均不携带建议。补全只编辑当前工作副本，不保存方法、不触发运算或预览、不变更数据契约。
- 前端回归检查覆盖光标范围、括号配对、长度、Unicode、IME、修饰键与跨行键盘选区、无匹配和 Escape。桌面 Chromium 检查依托隔离 PostgreSQL，使用两份合成草稿，对照补全前后的后端版本与公式，确认未发送方法写入/预览请求。

本切片不包括 Studio 窗口布局/最大化、分离的 Apply/Cancel 暂存、函数补全、收藏、外部参照及正式结果。Spectrum CSV 模式不变。

## 函数目录查找和插入

数值 Formula 的 Functions 窗口支持按名称、类别查找。对照 [固定版目录的插入交互](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/processing/EquationEditor.tsx#L1183-L1243) 与 [Math & Trig 的模板和光标位置](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L405-L425)。只有固定版模板已核对且当前目录标记支持对应离线签名的函数可以插入；其它条目仅供查找，尤其不自动填入可能不存在的 `[All]` 等引用。CSV 预览窗口仍只浏览目录。

插入替换打开目录时选定的 Formula 区间，保留其余文本，回到模板的输入位置。关闭不改草稿；源内容或文档变化会使旧选区失效。超出 512 字符时保留原样。一次插入对应一次工作台撤销，不自动保存，也不发起预览请求。它不是实时函数名补全、受管参考谱或完整 Equation Studio。

## 独立暂存 Formula 文本

方法处理步骤可打开 **Edit Formula separately**。只暂存所选 Equation 的 Formula 文本；声明的输入、输出变量、步骤参数、依赖与格式不能在此改动。保留既有的内联编辑和输入名补全。没有函数/光谱预览请求，不读取外部参考数据。

暂存由当前方法会话及处理链、步骤 UUID 标识。关闭前按 Escape 或 Cancel 会先确认放弃有改动的文本；若输入名建议打开，第一次 Escape 只收起建议。切换文档不会把文本带到另一份方法，关闭当前方法前须先处理暂存。不能借由快捷键或普通方法命令把暂存隐式保存。来源、修订、选中步骤或工作序号变化时必须取消并重开，不用相同文字掩盖中间变化。

Apply to draft 只提交一次工作副本变更和撤销快照，不自动保存或运行；文本未变则无撤销记录。服务端仍在明确保存时校验版本和配置；对这份编辑器未知的远端变化由原有保存冲突流程处理。这不是完整 Equation Studio，不实现输出变量改名与下游级联、显示格式编辑、收藏、受管参考谱或实时正式结果。
