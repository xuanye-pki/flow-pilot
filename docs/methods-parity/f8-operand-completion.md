# F8 · Equation Formula 输入名补全

这是 [#43](https://github.com/xuanye/flow-pilot/issues/43) 的一个独立交互切片，不是完整 Equation Studio。参考固定版本的 [Equation 键盘处理](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/processing/EquationEditor.tsx#L571-L600) 与 [括号内查找及替换](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L1103-L1150)。

- 在数值 Formula 中键入 `[` 后成对插入括号。建议只取当前步骤已声明且可引用的输入名，不区分大小写，支持中间字符匹配。用方向键选择，按 Tab 或 Enter 补全当前括号标记，光标留在补全项后。无匹配时不截获 Tab；Escape 只隐藏建议，不还原用户已编辑的内容。
- 输入法组合键、修饰键组合、Shift+Tab 和 Shift+方向键选区 维持原有行为。键盘焦点始终在 Formula；列表通过可访问名称、活动项和选中态提供反馈。
- 切换步骤、工作台文档，或离开 Formula 均不携带建议。补全只编辑当前工作副本，不保存方法、不触发运算或预览、不变更数据契约。
- 前端回归检查覆盖光标范围、括号配对、长度、Unicode、IME、修饰键与跨行键盘选区、无匹配和 Escape。桌面 Chromium 检查依托隔离 PostgreSQL，使用两份合成草稿，对照补全前后的后端版本与公式，确认未发送方法写入/预览请求。

本切片不包括 Studio 窗口布局/最大化、分离的 Apply/Cancel 暂存、函数补全、收藏、外部参照及正式结果。Spectrum CSV 模式不变。
