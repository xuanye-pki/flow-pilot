# A1 · Spectrum UV 方法区域视觉与操作基准

[Flow Pilot #6](https://github.com/xuanye/flow-pilot/issues/6) · [父规格 #5](https://github.com/xuanye/flow-pilot/issues/5) · [交接计划](../spectrum-uv-methods-handoff.md)

**参考库**：[Spectrum UV 固定版 `95cca4f6bfed288b2c152949bcd5c37f76421658`](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658)。119 个跟踪文件按 Git blob 对照校验；冻结锁文件安装和本机 Chromium 渲染，不改参考源码。**目标库**：[Flow Pilot `3442d32`](https://github.com/xuanye/flow-pilot/tree/3442d32433fbdfb02f38afaf978a9f0cc6b78018)。本文不改目标产品，也不以参考演示数据冒充目标真实验收。

- **视觉冻结对象**：方法工作区域；Flow Pilot 全局菜单、窗口边框和文档路由仍归宿主管理。默认布局、选中状态、文字行宽、字段/提示可达性和焦点均对齐，不以 UI 像素差替代操作结果。
- **证据等级**：**截图**证明在特定状态已渲染；**浏览器**证明运行脚本实际断言的行为；**源码**是可查的预期；**缺口**是参考缺失、未实测或目标要求更强。以下 owner 为承接 Issue，不是人名或实际指派。
- **持久化图例**：**会话**＝弹窗、菜单、筛选、可见性、选中、焦点、半输入、撤销/重做、编辑中预览；布局及主题/密度属于用户偏好。**方法草稿**＝仅目标 Server/PG 持久化，按带版本配置保存；**库**＝目标库的目录/身份/收藏；**固定修订/资源**＝目标版本化引用，不能依赖展示名或数组位置。参考应用默认 `LocalMethodService`，业务数据是内存镜像 + Zustand，刷新可重回种子；主题/密度才通过 `readPref/writePref` 写 localStorage。不是数据库、联机设备或签署证明。
- **目标映射**：以下 `acquisition`、`analysis` 等是交接计划建议路径，外部接口编号是目标责任，不应当成当前 DTO。现有 Flow Pilot 类型和 API 在 `web/flow-pilot-web/src/features/methods/{methodTypes,methodApi}.ts`，编辑器在 `MethodEditorWorkspace.tsx`，目前不等价于整份参考工作台。

## 逐控件验收索引

源路径前缀均为固定版 `src/`，测试目录为同版 `tests/`。每条都需要带实际配置的 target-side 用例。无数值约束的控件不写臆测默认值。方法类型/附件的所有精确枚举、单位和适用条件由 #7 核对，外部资源真实性由 #8 核对。更细的字段源代码行号见同目录 `a1-source-controls.tsv`；浏览器 ARIA 快照包含已观察标签、禁用、选中、控件值。

| 编号/负责人 | 源位置 | 入口与前置 → 动作 → 可观察结果/失败 | 默认、范围、单位 → 目标字段／持久化 | 视觉/验证索引 |
|---|---|---|---|---|
| L1.01 #13 | `components/explorer/MethodsExplorer.tsx:750+`、`common/ResizeHandle.tsx` | 库打开 → 拖左右分隔、Inspector 隐藏/恢复；窄宽操作仍可达且不改变筛选或选中方法 | 资源未改；窗格宽、高、开关＝偏好/会话 | `library-initial`；拖最小宽、键盘调整待补专测 |
| L1.02 #13 | `MethodsExplorer.tsx:398–470,775–927,1017–1094` | Folder Tree 切换 All/Favorites/真实目录，展开单支/全部；路径可逐级返回，子计数和当前范围一致 | `all`/`fav` 为虚拟组，不写数据库；`folderId` 只是列表范围，会话 | `library-initial`；每类节点截图、移后同步 |
| L1.03 #14 | `MethodsExplorer.tsx:470–492,571–734,943–986` | AG Grid Favorites/Method Name/Method Type/Status/Rev/Instrument/Modified/Actions；按允许列排序、搜索、类型/状态组合筛选、重置；无结果展示明确空态 | 空搜索、All Types、All Statuses；`GET /api/methods` 过滤、排序及分页，过滤器会话；`updatedAt` UTC 展示本地时间，显示修改人员 | `library-initial`, `library-filter-empty` |
| L1.04 #13/#16 | `MethodsExplorer.tsx:492–568,1120–1258`；`MethodInspectorPanel.tsx` | 单击/键盘焦点同步详情，双击/Enter/Open Method 打开；右键/Actions 菜单含 Open、Clone、Move、Add/Remove Favorite、Delete (Controlled)；锁态删除不可用 | 选中、行焦点、菜单＝会话；按 ID 连到详情，不以行序号做身份 | `library-selected`, `library-row-menu`, `editor-locked` |
| L1.05 #14/#43 | `MethodsExplorer.tsx:571–607,1223+`；`EquationEditor.tsx` | 方法星标切换与 Favorites 数量/范围可见；公式星标独立；两用户不共享 | 参考 `isFavorited` 是种子/内存；目标 `favorites` 和 `equation_favorites` 以当前主体隔离 | 参考可见≠隔离，目标双用户验证 |
| L2.01 #15 | `FolderTree.tsx`；`dialogs/FolderDialogs.tsx:41–188`；`librarySlice.ts` | 新建根/子目录、行菜单 Rename；同级名重名/空白/虚拟父节点拒绝且原目录不变 | 新建初始父级以当前真实目录为准；`folders.name/parent_id` 库 | 库目录树；`methodLibrary.test.ts`；目标 HTTP |
| L2.02 #15 | `FolderTree.tsx`；`FolderDialogs.tsx:351–492`；`librarySlice.ts` | 拖/Move to Folder，展开目标祖先并更新文件夹路径；拒绝自身、后代、非法目标，不能因失败选中不存在目录 | `parent_id`、版本，单次库事务 | `methodLibrary.test.ts`；并发反向移动需 PG |
| L2.03 #15 | `FolderDialogs.tsx:190–347`；`librarySlice.ts` | Delete Folder：标明包含内容，选改派位置后确认，取消无变更；改派失败全部回滚 | 原目录及内容 FKs，单次库事务；目标引用保护和报错 | 参考操作源码，PG 故障注入待验 |
| L2.04 #16 | `MethodsExplorer.tsx:188–215,1197–1258`；`FolderDialogs.tsx:497+`；`librarySlice.ts` | 行拖动/Move to Folder、Clone Method、Delete Method；移动路径/计数/详情同步；有引用和脏文档不静默丢弃 | 仅 `method.folder_id` 改动，固定修订不变；删除按目标归档策略 | 行菜单截图；未保存/旧引用在目标验收 |
| L3.01 #17 | `NewMethodDialog.tsx:184–375`；`documentSlice.ts:166–197` | New Method → Blank Method；先选 Instrument，再看六类型启用与 About 提示；可预设名称和目标目录及创建目录 | 默认 Lambda 365+ / Scanning Quant，机型切换后禁用组合不得创建；名称/目录可选；未首存的方法会话；就地建库目录是否随取消回滚需产品明确 | `new-method-blank`, `new-method-35-peak`，`methodTypes.e2e.ts` |
| L3.02 #17 | `NewMethodDialog.tsx:375–475`；`documentSlice.ts:198–225` | Clone Existing：过滤来源、选中、改名和选目录；Create Method 开新文档，不改变其来源；取消不得写方法库 | 来源稳定 ID/版本，新方法独立；首存前工作副本＝会话 | `new-method-clone`，目标首存与取消 |
| L3.03 #49 | `NewMethodDialog.tsx:475+`；`documentSlice.ts:227–245` | Import .wlmx：选择包，展示有效配置/资源、定位格式错误，确认后转可首存工作副本 | 参考仅按文件名造 Scan 种子，**不能**照搬成真实解析；目标 `/imports/preview` 及版本资源 | `new-method-import`（只证明入口）；真实样包见 #8 |
| L3.04 #9/#17/#37 | `SaveMethodDialog.tsx:53–80,128–257`；`documentSlice.ts:254+` | Save draft（首存或直接保存）、Save As/快捷键；改 Method Name/Description、Save In、Save Correction、Save Calibration；空名/校验失败禁止保存 | Save As 默认 `<name>_Copy`；描述沿用；目录优先当前有效目录；两个开关默认勾选且独立；首存/另存/草稿为 Server 事务 | `editor-save-as`；四种开关组合逐一比对本体与资源 |
| L3.05 #20 | `documentSlice.ts:254+` / 当前目标 `MethodVersionConflictDialog.tsx` | 两窗口同一版本保存，后者看到冲突，可继续/确认重载/另存；保留工作副本 | `expectedVersion`、请求 ID、409；目标专属，参考无真实并发 | 双会话 PG + 幂等请求；参考无图 |
| E1.01 #18 | `workbench/layout/DocumentTabBar.tsx`、`uiSlice.ts:54–99` | 窗口含 Methods 和独立文档条；相同 ID 重开聚焦现有标签，脏/锁视觉可辨；关闭有变更时确认并恢复合理选中 | `activeTab/openTabs/wavelengthDrafts/equationVarDrafts/formatDrafts` 会话；普通脏关闭是否提示见差异表 | `editor-acquisition`, `editor-locked`; `dataCollection.e2e.ts`, `processing.e2e.ts` |
| E1.02 #19 | `MethodWorkbench.tsx:76–128,255–374,401+`、`RightContextDock.tsx`、`MethodsWorkspace.tsx:16–77` | 左侧 Sample Info/各采集、专用区、适用处理链、输出；右侧 Preview/Inspector/Issues；点击错误 Jump to field 聚焦。Ctrl+S，Ctrl+Shift+S，Ctrl+Z/Y，F5 在独立编辑器/签名时隔离 | 类型变化切合法分区；徽标和校验派生，会话；服务端提交重校验，错误定位稳定字段/行/步骤 | `editor-validation`；`dataCollection.e2e.ts`、`processing.e2e.ts` |
| E2.01 #21/#24 | `DataCollectionSection.tsx:132–239`、`methodSchema.ts` | 连续扫描修改起止、Ordinate Mode；非法范围停预览、禁止提交；E1/E2 关闭 100%T/0A 与暗基线开关 | 190–1100 nm，start < end；默认 DNA 200–400 nm；`acquisition.start/end/ordinateType`＋`corrections` | `editor-acquisition`, `editor-validation`；`dataCollection.e2e.ts` |
| E2.02 #21 | `DataCollectionSection.tsx:242–402`；`methodSchema.ts` | 选择 Scan Speed、Data Interval、Slit Width、UV/Visible Lamp、Lamp Changeover；切速度触发非法间隔修正及提示；固定狭缝只显示 | 速度 nm/min，间隔、狭缝、切换波长 nm；能力随型号变化，参考 DNA 从 1.00 nm 随 1920 nm/min 改 2.00 nm；`acquisition` 草稿 | `editor-acquisition`；E2E 201→101 点与撤销 |
| E2.03 #22 | `DataCollectionSection.tsx:403+`；`methodSchema.ts` | Cycle Count、Immediate/Timed、Cycle Interval 单位；不是循环时隐藏相关输入；非法长度显示错误及预计下限，非法范围停估算 | s/min 按显示单位换算，测试计数 1000 非法；`acquisition.cycles`；时间/点数派生不落库 | `editor-acquisition`；`dataCollection.e2e.ts` |
| E2.04 #23/#26 | `DataCollectionSection.tsx:136–185`；`methodSchema.ts` | WavelengthProgram/Quant 输入或粘贴 nm，Enter/Add 提交追加整批，删除 Chip；保持输入顺序；批次非法时不部分采纳 | 波长 nm、由型号配置限制；`acquisition.wavelengths` 顺序写草稿，半输入按方法会话 | `dataCollection.e2e.ts`；目标验证重开 |
| E2.05 #27/#28 | `DataCollectionSection.tsx:132–185,329–330`；`TimeDriveSection.tsx:25–39` | TimeDrive 单波长、Duration、Time Unit、Sampling Interval、Response Time；Thermal 选离散波长，温控由 Ramp 驱动 | 采样、响应使用 s，Duration 的 s/min/h 可选，输入 363 在切单位时保留显示值；按类型 `acquisition` | `methodTypes.e2e.ts`，A2 型号矩阵 |
| E3.01 #29/#30 | `SampleTableSection.tsx:289–426`、`sampleEditing.ts` | Blank/Standard/Sample/Control；Samples 数量、Add Row、Duplicate、Move Row ↑/↓、Remove、拖排、单击编辑、Tab/Enter、Inspector；锁态和无选择禁用写入 | 数量从现有模板派生，输入草稿 blur/Enter 提交；样品稳定 ID、原顺序、动态列绑定；`samples` 草稿，选择会话 | `editor-samples`；`sampleTable.e2e.ts`, `format.e2e.ts` |
| E3.02 #31/#48 | `SampleTableSection.tsx:170–279,430+`、`utils/samplePaste.ts` | Paste Excel/Ctrl+V，权限拒绝→手动 TSV/CSV，映射表头、一批扩行、无效格提示、一次撤销；保护字段打开签名，取消零改动 | 2000 无警告，2001 警告；保护动作必须由目标服务端授权，整批事务；文本缓存会话 | `sampleTable.e2e.ts`, `format.e2e.ts`；已有签名对话框截图仅 UI |
| E4.01 #32 | `AccessoriesSection.tsx:134–192,280+` | Cell Changer、Model、Enabled Positions、Enable All、Autozero Cell；换池架确认重置，样品位置一次撤销 | `accessories.cellCount/settings.cellChanger` + `samples`；范围随已启用位置；按配置草稿存 | `editor-accessories`；`accessories.e2e.ts` |
| E4.02 #33 | `AccessoriesSection.tsx:224–271`、`utils/accessories.ts` | Peltier/PTCK、Control、Monitor、预测/校正探头、显示通道；运行时以硬件能力核实 | 温度 °C，校正和温控范围由类型/附件约束；`accessories.settings.peltier` | A2 + `accessories.e2e.ts`，真机未验证 |
| E4.03 #34 | `AccessoriesSection.tsx:193–218` | AutoSampler Model、Tray Layout、Autozero Position、流体时间；换托盘验证样品位置边界 | S23/S25 与托盘按能力，位置依托盘，时间看字段单位；`accessories.settings.autoSampler` | `accessories.e2e.ts`，A2 |
| E4.04 #35 | `AccessoriesSection.tsx:206–276` | Sipper/Stirrer、流体 timing、独立泵与速度、附件互斥；只校验激活配置 | 泵/搅拌以型号和附件允许项为准，不能把禁用项当设备支持；`accessories` 草稿 | `accessories.e2e.ts`，A2 |
| E5.01 #36/#37 | `SecondarySections.tsx:29–127` | Corrections→Collection Mode、100%T/0A、0%T Dark、Never Expire、Expires In；非法组合或引用失效可辨 | 有效期/单位写 `corrections`，真实校正资源版本引用；勿用本地路径 | 截图补齐与真资源验证；A3 |
| E5.02 #44/#45 | `SecondarySections.tsx:138+` | Report Template、Print/Export Frequency、Print to Database、Precision Mode、Digits、Linear Interpolation | `output/tableFormat` 草稿，模板/version 固定引用；精度改变只影响显示，不改科学数据 | 目标真实模板跳转，A3 |
| E5.03 #45 | `FormatTableWorkspace.tsx`、`ColumnEditor.tsx` | Sample Info→Format Table；选择表、Configure/Columns、添加规则或列、格式/顺序、Data Protection，Apply 或 Cancel/Discard；切文档保持隔离 | 独立临时草稿，Apply 一次写 `tableFormat` 等并入撤销组，之后方法保存才持久化 | `editor-format`；`format.e2e.ts` |
| E6.01 #24/#25/#26 | `BeerLawQuantSection.tsx:34+` | 仅 Quant：Component Name/Units/Ordinate、Signal Start/End、Baseline1/2、Calibration Type/Curve Fit、Force Zero/Recalibration、R²、Standard/Control tolerance、Extrapolation；扫描输入在扫描区间，离散类型必须从已采集列表选 | 波长 nm，阈值按模型约束，容差百分比；`analysis.quant` 草稿 | `methodTypes.e2e.ts`；A2 |
| E6.02 #25 | `CurveSections.tsx:56+`、`utils/methodCurves.ts` | Factor/Manual 模型显示 Factor 或 Slope/Intercept；标准点响应列与曲线；单标准缺响应、重复浓度、点数不足报错 | 响应按 Ordinate、浓度按指定单位；草稿保存标准响应/参数，曲线派生；签发资源见 A3 | `editor-calibration`；`methodTypes.e2e.ts` |
| E6.03 #27 | `TimeDriveSection.tsx:41+` | Rate→None/Slope/Endpoint；自动、手动、校正；Slope/Endpoint/Baseline 边界，酶活/底物开关及参数 | s；分子量 g/mol、光程 cm、消光系数 L/(mmol·cm)；`analysis.rate` 草稿 | `methodTypes.e2e.ts`，异常区间专测 |
| E6.04 #28 | `CurveSections.tsx:16–53` | Thermal→Ramp；Add Ramp，编辑每段起止/速度/保持，最低一段；删除后更新温控预览总时长；35 Peak 不可创建 | 温度 °C、速度 °C/min、总时长 min；`acquisition.ramps` 按序保存 | `new-method-35-peak`; `methodTypes.e2e.ts` + 温控图 |
| P1.01 #38–#42 | `ProcessingStudioSection.tsx:334–699`、`utils/processingChain.ts` | 仅显示当前方法允许前/后链，Add/Disable/Duplicate/Drag 或 ↑↓/Delete，若被引用先确认；禁用或删除时预览与下游行为明确 | 稳定 step ID、启用状态、顺序和引用；`preProcessChain/postProcessChain` 草稿；选中步会话 | `editor-processing`；`processing.e2e.ts` |
| P1.02 #39–#42 | `ProcessingStepParams.tsx`、`processingSchema.ts`、`ProcessingPreviewPane.tsx` | Smooth/Derivative/Normalize、Arithmetic/Difference、ConvertX/Y、Interpolate、PeakTable、Equation 的各参数及错误、当前步结果与下游预览 | 每种算子独立 schema、类型单位和边界；同样品对齐，预览序列缓存会话，科学验收需已知向量 | `processing.e2e.ts`、`processing.test.ts`；算法见 A3/#39–42 |
| P2.01 #42/#43 | `EquationEditor.tsx`、`ReferenceSpectrumDialog.tsx`、`processingSlice.ts` | Variable Name、Expression、Insert、函数/变量搜索/分类、公式收藏、引用谱导入、条件、最大化/恢复、结果与谱；Apply 或 Cancel、恢复原焦点 | 变量表达式/引用按步骤隔离；输入草稿与焦点仅当前编辑会话，Apply 一次回写组合，取消不污染；资源用稳定 ID/版本 | `editor-equation`；`processing.e2e.ts` |
| G1.01 #46/#47 | `MethodWorkbench.tsx:131–181,309–396`、`ESignDialog.tsx`、`complianceSlice.ts` | Draft/Unlocked 有 Lock (ES)，脏稿先保存；Locked 有 Unlock/Review/Approve，Reviewed 有 Unlock/Approve，Approved 可走 Unlock；签原因、确认或取消，锁态禁编辑 | 参考本地状态/模拟审计；目标权限、签署覆盖确切内容、状态迁移、审计回执，见 #8；锁上并不等于发布 | `editor-locked`；真实权限拒绝/过期/并发需与目标服务运行 |
| G1.02 #47 | `BottomStatusBar.tsx`、`AuditTrailDialog.tsx` | Workbench Status 显示审计入口/计数，按事件查看 actor/target/detail；无论取消还是未知结果都不能误报成功 | 参考种子及客户端事件；目标审计 ID 与 revision/旧新值关联、外部回执 | `sampleTable.e2e.ts` 仅示例审计；A3 外部契约 |
| G2.01 #11/#12/#50 | `MethodWorkbench.tsx:183–220,347–359`、`MethodsWorkspace.tsx:40–69` | Start acquisition/F5：非法配置跳 Issues；合法时目标必须传选定修订且设备明确支持，任务链接保留；AutoZero 只按已连接真实能力下发 | 参考 AutoZero 只提示；目标 `revisionId`→Measurement 快照；运行任务、样品、实测和软件配置独立 | `tasks.e2e.ts` 是参考任务模拟；设备、两版绑定需真实回归 |

## 差异和不得直接复制的行为

| 差异 | 发现 | 处理与所有者 |
|---|---|---|
| 方法库持久化和身份 | 参考缺少真实数据库、真实用户收藏隔离、锁/签名审计交易；本地服务即使有 HTTP 实现，也不改变默认 entrypoint | #9–#20、#46–#48：目标真 Server/PG、双身份、冲突、失败原子性；未完成不关闭。 |
| 首存前的可见性 | 参考的 Blank / Clone / Import 直接把 dirty/isNew 工作副本插入内存 `methods`，列表会查到；刷新后不再存在。这不是目标所需的“取消后库无记录”。 | #9/#17/#18：按目标规则将未首存工作副本与真实方法列表分开。 |
| 普通文档脏关闭 | `uiSlice.closeMethodTab` 针对未 Apply 的格式草稿阻止关闭；普通文档移除标签后仍在内存镜像，不等价于桌面应用常规丢弃确认 | #18：保留未提交状态，明确 Save/Discard/Cancel 的目标验收。 |
| 参考不是正式发布 | 本地工作台显示状态、数字版本和任务成功，不能由此推断服务器签署真实、Approved 即 Published 或 Revision 冻结 | #11/#12/#47/#50：显示配置有效、获准执行、预览来源三种不同状态。 |
| WLMX 文件 | 参考上传入口支持显示文件选择，但 `createImportedMethod` 从 fileName 生成种子；匹配截图不证明解析 | #8/#49：查规范/解析器/脱敏例和错误样例，否则保持明确不可用。 |
| 方法区域组件和宿主 | 参考显示顶栏英文、小行高原生网格、状态色等；Flow Pilot 不搬其顶栏、全局导航、文档路由、品牌色或其他独立模块 | #13 等：按同状态截图对齐方法区域与交互，宿主集成另测。 |
| 就地建目录后取消 | 方法首次保存前不写方法库；参考的就地新建目录经库操作立即生成，取消父弹窗并不代表目录回滚 | #15/#17：分别验方法不留残留、目录撤销/保留按已确认的产品语义执行。 |
| 光谱、曲线、设备 | 预览、拟合和 CSV 本地例仅证 UI；未读取真机能力或签署资源时不向客户显示为已验证 | #7/#8/#50：记录证据来源、版本、适用范围；无证据不把参考行为升级成正式能力。 |

## 截图基准和复现

- 参考样例：启动 `/methods`（根入口重定向），DNA_Purity_260_280（Scanning Quant / Draft / Lambda 365+，7 行种子）和 Protein_BCA_562（Wavelength Quant / Approved / Lambda 365+）。库可看到长度极端的 USP_857…和 mAb…名称。使用 stock fixture，不录入用户私有数据；脚本固定客户端时钟 `2026-12-19T00:00:00Z`，时区 UTC、locale en-US、DPR1、100% 浏览器缩放。
- 截图八组：视口 `1280×800`、`1440×900` 各搭配 Light Standard、Light Compact、Dark Standard、Dark Compact。截图命名：`<width>x<height>-<theme>-<density>--<scene>.png`；同名 `.aria.yml` 记录控件语义。调整后执行器逐个定位元素和断言可见性；SOP 比较时只掩蔽运行生成的时间标记，不掩蔽真实差异。
- 对比时先确认窗格宽和向下滚动位置一致；进一步补录最窄窗格、键盘焦点环、Tooltip、文件夹拖动中与拒绝、长表、每种设备专用弹窗、真实校正和输出。不要拿默认库页面与目标已有选中状态截图对比。
- 工具：Node 24.24.0、pnpm 11.25.0、Chromium 148.0.7778.97，使用参考包的 Playwright 1.66.0，固定字体取应用的 Noto Sans SC Variable / 桌面 CSS 字体栈；以 `index.json` 中计算字体栈为准。颜色与密度为应用自身偏好，不用浏览器强制着色。
- 从独立路径取已验证的 pinned checkout，`pnpm install --frozen-lockfile --ignore-scripts && pnpm dev --host 127.0.0.1 --port 5175 --strictPort`；用证据包脚本 `SPECTRUM_REF=<参考目录> BROWSER_EXE=<Chromium> BASE_URL=http://127.0.0.1:5175 node capture-reference.cjs`。原有测试可用同证据包 `upstream-playwright.config.cjs`，只覆写 Chromium 二进制、locale、DPR/基准视口，不修改测试源码。
- **本轮实测**：冻结 `pnpm build` 成功（Vite 只报告分块体积警告）；原版 33 个 Playwright E2E 全通过，运行约 2.9 分钟；`a1-visual-index.csv` 为 18 场景 × 8 矩阵的 144 对 PNG 和 ARIA 证据目录。每张 PNG 尺寸和每个页面 DPR/缩放均逐一核对。另以 `library-behavior.cjs` 实测五项：分隔器指针拖动与检查器显隐、搜索/类型/状态组合和重置、右键与 Shift+F10 菜单及 Enter 打开、选中父目录后新建子目录、未首存草稿短暂出现在参考库视图且刷新消失。
- 第一轮生产构建抓图得到 136 张；8 个 Equation Studio 场景因脚本把控件可访问名精确匹配为 `Expand` 而超时（非产品错误）。改用前缀匹配后补拍 8 张并完成断言，其他 136 张保留。证据包按两种分辨率分开，每包 72 个场景图和同名 ARIA 文件，可完整重放视觉比对。
- **验收边界**：这轮只冻结参考和定位目标差异。复现脚本、范围和待补项送独立 Review；不根据参考截图库自动关闭 #6，也不由此解锁真正依赖签名、设备或资源的后续工作。
