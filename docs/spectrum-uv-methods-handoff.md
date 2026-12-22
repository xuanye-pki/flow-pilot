# Flow Pilot 方法库与方法编辑器 1:1 复刻实施计划

交付对象为前端、服务端、数据库、科学算法和测试协作者。目标是在 Flow Pilot 工作台内完整实现 Spectrum UV 的方法库和编辑器，所有持久化、业务校验、权限和版本操作走真实 Server 与 PostgreSQL。以用户完成操作、重新打开看到的内容和失败时的数据安全为验收依据。

**开发期决策**　允许重建开发数据库。直接替换旧方法模型和接口，同步修改所有调用方。无需旧数据导入、旧接口适配、双写或新旧页面并存。本文是执行计划，下面新增的契约和表名均为建议设计，尚未实施。

## 1. 开工依据与边界

| 基线 | 固定版本与入口 |
|---|---|
| 参考仓库 | [https://github.com/xuanye/spectrum-uv](https://github.com/xuanye/spectrum-uv)，`95cca4f6bfed288b2c152949bcd5c37f76421658`。从 `src/features/methods/MethodsWorkspace.tsx`、`src/components/explorer/`、`src/components/workbench/MethodWorkbench.tsx`、`src/components/dialogs/` 进入 |
| 行为依据 | 参考仓库 `src/schemas/{methodSchema,processingSchema}.ts`、`src/store/slices/`、`src/utils/`、`src/adapters/`、`tests/`。先实际运行，再对照源码和测试。HANDOFF.md 仅作索引，不能以其中的通过数字代替本次验收 |
| 目标仓库 | 本仓库，基线提交 `7e3517daf0970c16e185dcddfd28a64b8ded88f6`。前端 `web/flow-pilot-web/src/features/methods/`、`src/app/workbenchComposition.tsx`（相对前端根目录），后端 `src/Modules/FlowPilot.Modules.Methods/`、`src/Hosts/FlowPilot.Server/Endpoints/MethodEndpoints.cs` 和同一 Host 的 `Persistence/Migrations/` |
| 约束 | [术语](../CONTEXT.md)、[首发基线](architecture/00-first-release-baseline.md)、[模块边界](architecture/01-system-and-modules.md)、[科学数据](architecture/02-domain-and-scientific-data.md)、[不变量](architecture/12-invariants.md)、[前端规则](../web/flow-pilot-web/AGENTS.md)、[开发指南](development.md)、[验收规范](architecture/04-verification-and-release.md) |

现状中 0013 建立扫描草稿与修订，0015 扩展五个类型值，参数仍共用 `MpWavelengthScanParameters`，采集类型固定为 `MpWavelengthScan`。新模型统一使用 `TimeDrive`，移除旧拼写 `Timedrive`。方法类型、仪器型号、已验证的采集能力分开建模。

**复刻范围**　方法区域内的布局、英文文案、图标、尺寸、顺序、默认值、禁用条件、提示、焦点、键盘、拖放、图表、对话框、错误与关闭行为均纳入。保留 Flow Pilot 全局导航、文档会话及命令路由。方法入口关联的任务启动、报告模板、仪器能力、审计等必须接通对应边界。独立任务中心、结果浏览器和其他系统模块不整体搬迁。方法中可配置的项目全部保留。新硬件驱动和正式算法认证单独验收，禁止用预览结果或模拟设备冒充正式执行。

**首次交付物**　负责人先在 GitHub 父 Issue 附上逐控件对照表，按下表编号拆子项。每行记录参考文件及行号、入口与前置状态、操作、期望结果、默认值/范围/单位、目标字段与 API、持久化位置、自动化用例、截图、负责人和状态。包括右键菜单、折叠区、快捷键、空态和异常路径。每个只在浏览器存在的状态也要注明原因。参考版本以后新增的功能单独登记。差异必须附原因和产品确认，未确认的差异保持未完成。

## 2. 功能验收清单

| 编号 | 必须交付 | 代表性验收 |
|---|---|---|
| L1 库视图 | 三栏可调宽布局、文件夹树与虚拟分组、面包屑、AG Grid 列与排序、搜索、类型及状态组合筛选、重置、收藏、检查器显示与隐藏、双击打开、行菜单及选中联动 | 组合筛选后移动方法，列表、计数、路径和详情同步。两个用户收藏隔离 |
| L2 目录与方法 | 目录新建、重命名、展开折叠、拖动换父级、删除及内容改派，方法移动、复制、删除及引用保护 | 禁止循环、非法目标和重名。改派失败整笔回滚。已打开的脏文档不能被静默丢弃 |
| L3 新建与保存 | Blank、Clone Existing、Import .wlmx，型号和方法类型联动，选择目录或就地建目录。Save、Save As、名称、描述、Save Correction、Save Calibration | 新建和克隆首次保存前仅有本地会话，取消无库记录。另存产生新身份，原记录不变。分别核对两个保存选项的四种组合 |
| E1 文档 | 多标签切换、脏标记、锁定、关闭确认、重复打开定位、分区树与计数、检查器、Undo/Redo、快捷键、校验汇总和跳转 | A 留下非法数字，切到 B 保存后返回 A，输入与撤销栈仍独立。直接保存、对话框和快捷键遵循相同校验 |
| E2 采集 | 按类型切换连续扫描、离散波长、时间与温度配置。覆盖纵坐标、光源切换、狭缝、速度与间隔、重复周期、点数、时间和图形预览 | E1/E2 与基线互斥，范围非法时停止误导预览。离散点保持顺序。周期估算标注为预计值，不据此推导设备调度 |
| E3 样品 | Blank、Standard、Sample、Control，分组、标签、动态列、增删复制、拖排、单击编辑、Tab/Enter、检查器、保护字段、TSV/CSV 粘贴与剪贴板拒绝后手动粘贴 | 列头映射、超出追加、坏单元格定位、整批一次撤销。2000 与 2001 行验证警告边界。受保护单元格单改和批改均需授权 |
| E4 附件 | Cell Changer、Peltier、AutoSampler、Sipper、Stirrer，型号过滤、互斥、位置、Autozero、温度、托盘、泵与搅拌参数，联动样品列 | 切换附件和样品位置一次撤销。仅激活项参加相应校验。按能力测试 PTCK、S23/S25、泵及越界，缺失能力不能虚构 |
| E5 校正与输出 | 基线来源、100%T/0A、暗基线、有效期、报告模板及版本、输出频率、Print to Database、精度模式、位数、插值、Format Table 独立编辑区 | 应用、取消、切文档、重开后核对每张表的列、顺序和格式。显示精度不截断科学值，失效引用有明确提示 |
| E6 专用分析 | Beer’s Law Quant、Calibration、Rate、Ramp，逐项移植曲线、标准点、拟合、参数、图表、错误和联动 | 两种定量均测试单标准缺响应、重复水平及不足点。时间区间、升降温阶段边界按源用例验证 |
| P1 处理链 | 依据 `getProcessingTabsForMethod` 决定前后链可见性及名称。插入、禁用、复制、排序、依赖删除确认、参数编辑、每步预览与下游影响 | 顺序、稳定步骤 ID 和依赖重开不变。删除被引用步骤不可留下无提示悬空引用 |
| P2 公式 | Equation Studio、函数目录、变量及收藏、引用谱导入、错误字符定位、最大化和折叠、实时结果与光谱、Apply/Cancel、快捷键隔离 | 编辑期间不污染主链，Apply 一次撤销，Cancel 完全还原。跨方法、链和步骤的未提交变量隔离 |
| G1 受控操作 | Draft、Unlocked、Locked、Reviewed、Approved，锁定、解锁、复核、批准、签名、原因、审计查看、只读拦截 | 无权限直接请求也被拒绝。过期签名、取消、并发改动不生效。审计能指向确切版本及旧值和新值 |
| G2 外部入口 | 方法启动任务、选择固定修订、仪器能力、模板、校正与参考谱引用 | 传递确切修订，后续编辑不改变既有绑定。未支持执行的类型明确说明原因，禁止降级成普通扫描 |

**本轮方法编辑验收范围：** #45 的 Format Table 仅配置方法样品表；结果表在样品表基础上另加处理输出字段，不将结果列编辑纳入 #45。固定参考版全局精度与线性插值在 Output & Options，不在样品 Format Table 中；不以处理链的 Interpolate 算子替代全局插值验收。#49 当前只验界面和明确不可用的导入入口，不上传或解析 `.wlmx`。这些范围说明不将原票其余验收项视为完成。

### 逐类型覆盖

所有类型都对照 Sample Info、Data Collection、Accessories、Corrections、适用处理链、Output 和表格格式。专用差异由下表驱动参数化用例，不能用一张扫描表单换标题实现。

| 方法键 | 额外核验 |
|---|---|
| Scan | 连续波长范围、步长、速度、扫描周期、光谱预览 |
| ScanningQuant | 扫描采集、定量输入波长与扫描范围联动、Beer’s Law Quant 和 Calibration |
| WavelengthProgram | 离散波长增删编辑、粘贴校验、离散预览和顺序 |
| WavelengthQuant | 离散波长与定量响应绑定、Beer’s Law Quant 和 Calibration |
| TimeDrive | 时间序列参数、时间轴、Rate 区间与速率配置 |
| ThermalDenaturation | 温度控制能力、Ramp 阶段与曲线。Lambda 35 Peak 禁用此类型 |

四个配置型号为 Lambda 365+、Lambda 365、Lambda 35 Peak、Lambda 45。对 6×4 组合逐一记录可建、不可建和理由。以参考代码核实每项默认值与显示条件，执行时再由 Server 核实真实设备能力。

处理算子逐个建立输入、参数、输出和非法样例，覆盖 Smooth、Derivative、Normalize、Arithmetic、Difference、ConvertX、ConvertY、Interpolate、PeakTable、Equation。对照 `equationEngine.ts`、`processingChain.ts`、`spectrumEngine.ts` 枚举全部函数（参考说明为 47 个，开工以注册表复核）、8 类目标表和 Pending。验证标量、向量、谱、谱向量、无效值、按样品身份对齐、标签、参考广播、MetaD、缺失输入和单位。前后端共享测试向量，数值容差按算子记录依据。不得直接执行用户脚本。

## 3. 后端与前端的交付契约

每个功能由同一任务贯穿 UI、OpenAPI、Server、数据库和测试。先定义带类型的 C# 请求与响应，再导出 OpenAPI 并生成 TypeScript，禁止直接维护两套手写接口。前端复用参考组件、纯函数和测试，替换全局 store、种子、Local Service 和身份逻辑。使用 Flow Pilot 的工作台会话、主题、MUI 适配器及现有查询机制。引入组件前核对版本、许可和样式，不复制整套应用外壳或 lockfile。

### API 草案

下列路径相对 `/api/methods`。由 Host 负责 HTTP 映射，Methods 负责方法业务规则。契约设计时对照现有路由和调用者一次性替换。

| 契约组 | 建议操作与语义 |
|---|---|
| 能力与模板 | `GET /capabilities` 返回型号、类型、字段约束、配置能力及可执行性。模板和附件能力从各自所有者读取，区分离线配置与已连接设备 |
| 库 | `GET /folders`、`POST /folders`、`PATCH /folders/{id}`、`DELETE /folders/{id}` 支持明确改派目标。根路径 GET 支持目录、关键字、类型、状态、个人收藏、稳定排序与分页。详情 GET /{id} |
| 写入 | 根路径 POST 首存、克隆和另存，带来源信息和完整配置。PUT /{id}/draft 携带预期版本。PATCH /{id} 处理移动等库属性，DELETE /{id} 归档。PUT/DELETE /{id}/favorite 仅作用于当前主体 |
| 校验与修订 | POST /validate 接受尚无 ID 的候选配置，返回字段路径、行或步骤 ID、错误码、严重度和派生值。保存与发布在服务端重新验证。POST /{id}/revisions 固定已保存版本，GET /revisions 与 GET /revisions/{id} 供选择、查看和绑定 |
| 受控动作 | POST /{id}/transitions 接收动作、预期版本、原因及外部签名凭据引用。GET /{id}/audit 经授权查询。禁止任意 PATCH 状态或相信客户端提交的签名人 |
| 资源 | POST /imports/preview 上传并验证方法包，确认后通过首存提交。参考谱、公式收藏、模板与校正资源按所有者提供查询及导入契约，方法仅保存稳定引用与必要快照 |

建议配置封套包含 `schemaVersion`、`methodType`、`instrumentModel`、按类型区分的 `acquisition`、`samples`、`accessories`、`corrections`、`analysis`、`preProcessChain`、`postProcessChain`、`output`、`tableFormat`。分别定义六种合法结构和算子参数。拒绝未知类型、非法组合与失效引用。保留行和步骤稳定标识、数组顺序、单位、原始精度和显式缺失值。输入中的半个数字、焦点、选中项、撤销栈和预览缓存仅在会话内。

**保存与执行规则**

1. 打开方法时取得内容版本和库属性版本。编辑先本地反馈，保存前统一提交当前控件输入。若格式或公式仍在独立编辑，要求先应用或取消。错误定位到具体分区和控件，保留用户输入。
2. 保存按预期版本原子写入。冲突返回 409 和当前版本，保留工作副本，可重新加载或另存。创建、发布、签名等带请求标识，响应丢失时查询原结果，同一标识不得重复生成版本或审计。校验、权限、资源缺失分别按项目错误契约返回。
3. 冻结参考项目各状态下可用动作表，服务端按表执行。建议 Draft/Unlocked 可编辑，锁定后只读，复核与批准绑定确切内容，授权解锁产生新的可编辑版本，旧批准不得继承。保护字段修改在服务端比对旧值并验证签名覆盖范围，批量全成或全败。
4. 保留 Flow Pilot 显式发布能力。保存、批准、发布和实际执行分别记录。发布资格按产品审批规则核定，不自动以 Approved 代替发布。固定采集绑定使用 revisionId，实际采集由 Measurement 冻结 MethodSnapshot。处理配置修订和正式计算快照按科学处理模块契约生成，禁止复用采集修订 ID 冒充处理依据。

## 4. PostgreSQL 全新建库方案

建议使用 `methods` schema。可检索身份、并发、权限关联与引用关系使用关系表，嵌套科学配置以有版本的完整 JSONB 文档保存。由服务端类型模型校验并生成索引字段。避免把每个 UI 控件拆成一张表。

| 建议表 | 关键字段和约束 |
|---|---|
| folders | id UUID、parent_id 自引用、name、normalized_name、row_version、创建和更新主体与时间。同级名称唯一，根级同样约束。移动时在事务内防止并发成环。虚拟组不写表 |
| methods | id UUID、code 唯一、folder_id、name、description、method_type、instrument_model、status、draft_version、row_version、latest_revision_id、archived_at、创建及修改主体与 UTC 时间。目录、类型、状态与更新时间组合索引按实际查询验证 |
| draft_versions | (method_id, version) 主键、schema_version、content JSONB、内容摘要、来源方法和版本、保存者及时间。每次实际保存追加，主表指向当前版本。临时输入不写入 |
| revisions | id UUID、method_id、revision_number、draft_version、发布时名称和编码、完整配置及有效参数、语义摘要、能力与算法版本依据、发布者与时间。方法内修订号唯一，同一草稿不得重复发布，复合外键确保指针属于本方法 |
| favorites / equation_favorites | 前者以主体与方法联合唯一，后者保存所有者、名称、公式与变量定义。查询按当前主体隔离 |
| resource_refs | 所属方法及版本、引用用途、稳定资源 ID、资源版本和内容摘要。对参考谱、模板、校正和曲线逐项核验。谱文件由受管存储所有者维护，禁止将本机路径当作持久引用 |
| transitions / command_receipts | 前者追加记录状态变更、内容版本、原因、主体、签名及审计关联 ID。后者以主体、操作和请求 ID 唯一，记录请求摘要与结果引用。外部审计由 Product Security 持有，避免保存认证秘密 |

目录改派、草稿追加及当前指针、发布及资源引用、状态变更及本地回执分别保证事务一致性。跨模块只走公开契约。外部签名或审计确认失败时不得显示成功，结果未知时凭关联 ID 核对。归档不级联删除历史修订。方法内样品为配置模板，运行样品身份归 Samples，实测数据归 Scientific Data。

归档方法不再出现在新测量或工作流的新绑定选项中；已固定的工作流仍显示并使用原修订，历史可按原 ID 读取。独立测量界面保留已选中的归档修订供查看，并阻止用它开始新扫描。

自 [#216](https://github.com/xuanye/flow-pilot/pull/216) 起，归档提交对独立测量检查可见时，`GET /api/acquisitions/method-check` 返回 `MethodArchived` 兼容性问题，`POST /api/acquisitions` 拒绝新启动（`MethodIncompatible`），不建立新的采集或仪器操作。已受理请求的同键同语义重试按既有规则返回原回执，不重复调度。

归档与采集受理分属不同事务；若启动先通过归档检查、归档在该启动建立 `Armed` 前提交，此重叠顺序未被串行化。归档不取消已受理的采集。归档提交仍重新读取工作流引用，但不跨模块加锁，也不冻结其他会话的引用写入；历史修订内容保持不变，库目录等元数据仍可按目录管理规则改派。

**线性池架（#32）** 按固定参考版的物理槽位配置，`8+1` 的样品槽为 1–8，不把额外参考位置当作可分配样品位。样品位只可选已启用的物理槽，固定 Autozero 可选同一池架中未启用为样品位的物理槽。配置改动与必要的样品重新指派同一条撤销记录；已有的有效位置保留，停用时保留但隐藏位置，读取草稿和历史修订时不改写位置。Flow Pilot 明确拒绝与 Legacy AutoSampler 同时启用，比参考界面的独立开关更严格。粘贴时，显式填写无效槽位会跳过该行，不会替换成默认位置；只有未提供槽位才分配默认值。同组其他有效行的共享名称和类型仍可同步，槽位不随组字段改变。范围仅为离线配置；启用后不能发布执行，型号选项来自 Server 的编辑器能力而非已连接的实物。PTCK 和 AutoSampler 的详细配置分别由 #33 和 #34 接入，需另行核实能力与真机验证。

**重建顺序**

1. 数据库负责人盘点全部迁移、建库入口、迁移登记机制、测试夹具、种子及 SQL 引用，特别核对 0013、0014、0015 和后续工作流、采集证据关联。保留其他业务域的建表和约束，禁止只删除三份 SQL。
2. 在现有迁移机制内整理干净的初始化序列，按实际外键顺序建表。同步替换旧扫描专用仓储、服务注册、OpenAPI、前端客户端、修订选择器、工作流设计与运行、采集准备、快照及测试。扫描设备专用参数仅在确实需要的执行边界保留。
3. 提供可重复执行的开发库重建脚本和说明。默认新建隔离空库，显式校验开发环境和目标库名，拒绝共享与生产目标。需要清空时先显示目标并确认。凭据只取环境变量。种子仅装入开发或测试库。
4. 用两个独立空库分别运行初始化，对比结构、约束与种子。重启 Server 验证初始化不会重复插入。验证六类草稿及修订、跨用户隔离、并发保存、事务故障回滚、历史绑定。开发期失败可修正初始化后重建，无旧库升级验收。

## 5. 分工、依赖和交付顺序

| 工作包 | 主责 | 前置 | 合并前必须演示 |
|---|---|---|---|
| A 基准冻结 | 产品、QA、前后端负责人 | 无 | 逐控件清单、四型号矩阵、状态动作表、参考截图与测试数据，列出真实依赖和未决差异 |
| B 全链路样板 | 服务端、数据库、前端各一人 | A | 空库启动 → 新建 Scan → 修改 → 校验 → 首存 → 重启重开 → 发布 → 工作流绑定 → 再编辑仍引用原修订。同步通过生成客户端及旧调用方编译 |
| C 方法库 | 前端甲、服务端甲 | B | L1–L3、E1，真实目录、收藏、另存、冲突、删除与导入入口 |
| D 采集与分析 | 前端乙、方法领域负责人 | B | E2、E6，六类配置与全部型号组合，前后端规则一致 |
| E 样品与附件 | 前端丙、服务端乙 | B，协调 D 的能力契约 | E3、E4，动态列、整批保护、附件联动与大表 |
| F 处理与输出 | 科学处理、前端、报告协作者 | B，复用 D/E 样例 | P1、P2、E5，算子和函数向量、引用谱、格式、保存重开 |
| G 受控与外部集成 | 安全、服务端、设备集成 | A 即可核实接口，B 后接入 | G1、G2、真实方法包导入、受保护粘贴、审计、拒绝路径与任务入口 |
| H 总验收 | QA 和各包负责人 | C–G | 全量矩阵、两仓对照、空库重建、故障与回归证据，所有差异逐条签收 |

建议先交付 A、B，再并行 C–G。每个工作包可拆小 PR，按纵向功能合并。指定一人维护共享配置模型、迁移顺序与 OpenAPI 生成，避免多个分支独立定义相同字段。完成 A 后按控件数量、外部依赖和可用人力给出日期。不要把未核实的设备、签名或文件格式依赖计作已经完成。

### 开工当天应追踪的依赖

本轮已核实的责任域、所需官方非生产材料与阻塞子票见 [#8 外部契约交接记录](https://github.com/xuanye/flow-pilot/issues/8#issuecomment-7937209795)；真实身份、签名、权限、科学资源及仪器验收仍待相应负责人确认，不能用模拟资料替代。

| 依赖 | 证据与处理 |
|---|---|
| .wlmx | 参考 `src/store/slices/documentSlice.ts` 的 createImportedMethod 只按文件名创建 Scan 种子。找实际格式规范、可用解析器和脱敏样包。测试合法、损坏、未知版本、缺资源及同名不同内容。必须比对导入参数，禁止以假数据返回成功。缺资料时保持明确不可用，登记阻塞 |
| 签名与审计 | 核对 Product Security 的身份、权限、签名绑定、审计回执与失败恢复。确认复核/批准权限及发布条件。没有真实集成证据时仅标记交互验收，不能宣称法规合规 |
| 设备和科学资源 | 分别确认型号和附件能力来源、参考谱格式、校正和曲线资源、报告模板服务及算法版本。离线预览标注来源，缺真实能力时阻止相应执行，保留编辑和保存能力 |

**温控附件（#33）** Server 的方法编辑能力来源于固定参考型号表，并非已连接设备报告的能力。Lambda 365/365+ 提供 PTCK 离线配置，Lambda 45 提供 Routine，Lambda 35 Peak 不提供温控配置。PTCK 启用时联动 1+1/6+1 池架、Autozero 与样品位置；停用 PTCK 回到常规池架，停用联动池架会同时停用 PTCK。Routine 的样品目标温度仅在温控开启时显示；无覆盖值时继承方法目标，显式 0 °C 不等同于缺失。相比参考版，Flow Pilot 停用后保留原始样品温度输入（含可存储的未完成输入），重新启用后须通过校验才能保存；最多 64 字符且不接受空字符。保存的是设定及校正参数，不是实测或预测出的温度；未验证设备执行链前不能发布温控方法。

**Legacy AutoSampler（#34）** 按固定参考版，S23 支持 21/60/90/96 位托盘，S25 支持 21/60/90 位；启用默认 S23、60 位、Autozero 1、130 mm、冲洗，流路时间各 2 秒。样品进样位置不得占用 Autozero；归位可选 Original 或可用托盘位，冲洗只能去 Rinse Port。针深 0–152 mm，吸样、冲洗／归位、延迟各 0–9999 s；样品可保留明确的覆盖值（含 0）或继承方法值。切换型号、托盘、Autozero 或冲洗方式时保留兼容位置，需要改写已选位置时先显示变更，确认后与配置一起撤销；取消不改动。停用保留原始配置和样品值，不改历史或在读取时重分配。Flow Pilot 明确拒绝线性池架及其联动 PTCK 与 AutoSampler 并用。未知型号／托盘、S10 或自定义布局不能从参考服务推导；参考矩阵不是已连接硬件的能力，启用后不能发布或执行。

**Sipper 与磁力搅拌器（#35）** 固定参考矩阵中 Lambda 365+/365 可配置 Sipper 及独立的泵速 0.01–100 rpm；Lambda 45 可配置 Sipper，但不显示、不校验泵速，保留已保存的休眠值；Lambda 35 Peak 两者都不可用。磁力搅拌器仅 Lambda 365+，使用 Stop/Low/Medium/High 档位，不推导 rpm。Sipper 吸样、冲洗／归位及延迟各 0–9999 s，默认各 2 s，默认冲洗、冲洗前不提醒；仅当开启 Sipper 时显示三个可继承方法值的样品时间列。停用隐藏列、保留原始覆盖值，不校验休眠值的数值含义，但仍检查长度和空字符；重新开启后重新校验。开关与样品列一次撤销。固定参考允许 Sipper 与其他已知附件并用；Flow Pilot 仍拒绝 #34 的 AutoSampler 与线性池架／联动 PTCK 组合，不发明额外互斥。无真实安装、独立泵 SDK 或搅拌执行证据，均只能离线编辑；启用后不能发布或执行。

## 6. 验收与交接

**视觉和交互**　同一浏览器、字体、缩放、DPR 和夹具，在 1280×800、1440×900 下分别覆盖 Light/Dark × Standard/Compact。截图比较方法内容区，单独验收与宿主外壳的衔接。覆盖三栏最窄宽度、弹层、Tooltip、空态、错误、锁定、长表、图表和键盘操作。只屏蔽动态时间等确定的非业务差异。每个差异附参考图、目标图及解释。

**测试迁移**　从参考 `tests/` 中的 methodLibrary、methodTypes、dataCollection、accessories、sampleTable、processing、format、dtoAdapters 和 services 提取方法行为用例。补足方法库端到端和真实 Server/PostgreSQL 测试。所有类型使用非默认配置，保存后清除浏览器会话、重启服务、重新读取并做语义深比较，覆盖顺序、缺失值、资源版本与精度。直接向 API 提交非法数据验证服务器拦截。禁止用 mock 替代数据库验收。

**关键反例**　两窗口持同一版本保存仅一次成功，另一份可另存。超时后重复提交不重复创建。并发互移目录不成环。锁定后旧窗口不能写入。受保护批量操作取消后零修改。已绑定的修订在方法改名、归档、解锁、新发布后仍能还原。SDK 不支持的类型不能向 DeviceHost 发送扫描命令。

**实施期间的验证命令**　在仓库根目录按开发指南完成依赖还原和独立测试库配置后执行。以下是交付要求，本计划编写阶段未运行这些测试。

```powershell
dotnet test tests/Methods.Tests/Methods.Tests.csproj --no-restore
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore
dotnet test tests/ArchitectureTests/ArchitectureTests.csproj --no-restore
pnpm --dir web/flow-pilot-web api:export
pnpm --dir web/flow-pilot-web api:generate
pnpm --dir web/flow-pilot-web check
pnpm --dir web/flow-pilot-web test
pnpm --dir web/flow-pilot-web build
dotnet build FlowPilot.sln --no-restore
dotnet test FlowPilot.sln --no-build --no-restore
git diff --check
```

契约变化时先构建相关 Server 再导出和生成，提交生成结果。QA 在 A、B 中确认浏览器测试入口、重建脚本与真实数据库测试启用条件，补录实际命令、通过数、跳过数和证据路径。未启用数据库、浏览器或硬件的绿色测试不能替代相应验收。

**完成定义**　每个 Issue 附对照表编号、改动文件、协议及表结构变化、验证命令与结果、截图或录像、未覆盖项和阻塞人。分别报告 UI 对照、真实持久化、工作流绑定、外部签名、文件互操作、设备执行证据。功能缺失、静默回退、模拟成功和未确认差异均阻止相应条目关闭。只有全部范围内条目通过或经产品明确变更范围，才可宣布整体完成。

## 可直接转发的首个任务

> 以本文两份提交为基准，先完成 A 的逐控件对照表和外部依赖核对，再交付 B 的 Scan 全链路。开发数据库可重建，直接使用新的六类型模型，无需保留旧数据或兼容接口。首个演示必须从空库开始，经过真实 Server 保存、重启读取、发布、绑定和再次编辑，证明工作流仍使用原修订。提交代码、建库说明、自动化结果与对照截图后，按 C–G 分工推进。任何参考项目中的演示行为都要列出真实实现及验收证据，无法接通的项目明确标记阻塞。
