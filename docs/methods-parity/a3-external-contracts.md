# A3 · 方法编辑外部契约核实（#8）

**范围：** [Flow Pilot #8](https://github.com/xuanye/flow-pilot/issues/8) / [父需求 #5](https://github.com/xuanye/flow-pilot/issues/5)，依据 [Spectrum UV 固定参考版](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658) 和 [Flow Pilot 3442d32](https://github.com/xuanye/flow-pilot/tree/3442d32433fbdfb02f38afaf978a9f0cc6b78018)。本项只调查、复现并登记契约；不修改产品行为。

**结论：** 能冻结参考界面、已有服务代码边界和需补齐的验收证据。现有资料不能证明 Product Security 集成、真实 `.wlmx` 互操作、报告模板交付或六类方法设备执行。源库中名称相似的端点、样例或预览不是正式契约。

- **参考已验**：固定版源代码，或标明的本地测试；不能据此声称生产行为。
- **目标已见**：Flow Pilot 当前提交中的实现/测试源码；如未重跑则只作源码证据。
- **待负责人确认**：现有仓库无适用的外部规范、真实环境或代表样本。仅批准后的业务范围和测试环境可以解除此类阻塞。

## 1. Product Security、签名、审计

参考工作台的界面状态如下。状态行是 **UI 基准**，不是角色权限表。

| 参考状态/操作 | 固定版可观察行为 | 正式契约待证 |
| --- | --- | --- |
| Draft / Unlocked | 可编辑；Lock (ES) 遇到未保存改动先提示保存；Save As 可独立使用。 | 谁能保存/锁定、对象级权限、必须审计哪些字段。 |
| Locked | 只读；Unlock、Review、Approve 均出现，允许在界面直接从 Locked 选 Approve。 | QA 与最终审批的实际角色、顺序、是否要求不同人员、何时要求原因。不要把该参考界面当作批准规则。 |
| Reviewed | 只读；有 Unlock / Approve。 | 复核绑定的修订与内容范围、审批资格。 |
| Approved | 只读；有 Unlock / Save As。Unlock 的参考行为会增加版本并重新允许编辑。 | 解锁后的身份/修订流转和审批隔离；Approved 不是 Flow Pilot 的 Published。 |
| 保护单格 / 批量粘贴 | 浏览器弹确认；取消不提交；批量确认后一次提交并写入本地审计摘要。 | 必须由 Server 比对实际覆盖范围和旧/新值；整批成功或整批不变；审计原始字段级详情，不以界面摘要替代。 |

**证据与差异：**
1. 固定版 [MethodWorkbench 131–180、299–345](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/MethodWorkbench.tsx#L131-L180) 和 [sampleEditing](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/sampleEditing.ts) 实现上述用户操作。参考 [ESignDialog 36–47](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/dialogs/ESignDialog.tsx#L36-L47) 调用本地回调，[complianceSlice](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/store/slices/complianceSlice.ts) 将状态和日志保存在会话 store。受保护编辑审计记录具体测试人、值和本地摘要；方法状态动作的回调只传原因给日志，不是权威主体/审计事实。
2. 固定版 [HttpMethodService 172–202](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/services/http/httpServices.ts#L172-L202) 可见 `lock-es` 请求形状（对象 ID、revision、可选原因和既有签名凭据引用）以及 audit 查询的元数据形状；映射后的 audit entries 为空。HTTP 类没有这项的签名签发、独立 Review/Approve、按请求号查确切结算或真实审计回执。服务注册默认为 local，方法工作台回调不走 HTTP。**这些都是适配线索，不是 EXT-01 权威规范。**
3. 目标 [ProductSecurity 目录](../../src/Integrations/ProductSecurity) 只有占位， [CP-08](../architecture/10-coordination-protocols.md) 规定复用既有系统并区分签署事实与业务提交。现有 [MethodEndpoints](../../src/Hosts/FlowPilot.Server/Endpoints/MethodEndpoints.cs) 的发布按预期草稿版本与校验结果显式创建不可变修订；已认证主体（若存在）作为元数据，不代表受控对象许可。 [PostgresWavelengthScanMethods 404–456](../../src/Modules/FlowPilot.Modules.Methods/Infrastructure/PostgresWavelengthScanMethods.cs#L404-L456) 同一草稿版本可返回已存在的修订，这是当前发布行为，不是外部签名/审计的命令回执。没有发现 Methods 的权威受控授权、绑定、签发、审计转接和未知结果查询。
4. 未验证权限/主体映射、签名和业务提交顺序、真实拒绝及恢复、签名记录不可转用、确切审计条目或任何法规合规结论。

**交接给 EXT-01 与 Methods（阻塞 #46）：**
- 请安全负责人提供官方 SDK/服务版本及测试身份和权限表（域内操作、对象范围、QA/审批谁可做、发布资格、理由要求），可复用的签名与审计接口及非生产测试端点。不要发送密码、令牌或真实审计内容。
- 请 Methods 与其确认业务绑定：以服务端解析出的主体、操作、方法 ID、预期配置修订、实际被签内容/受保护变更范围、原因、稳定请求关联 ID 为最低业务字段；实现细节仍需对方批准。客户端不得声明谁签名。
- 真实验收用授权测试夹具：预期成功产生一条可回查的签名/业务/审计关联链；取消、过期、对象权限不足、签后版本变化均不提交；网络响应丢失使用同一请求关联查询确定原结果，只有业务提交及规定审计均得到证据才显示成功；同一操作重试不新增修订或重复审计。审批、发布和采集启动各自验收，不能互相取代。既有正式结果和旧修订不能被解锁改写。

## 2. `.wlmx` 真的读了什么？

- 固定版 [NewMethodDialog](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/dialogs/NewMethodDialog.tsx#L132-L181) 从用户选取/拖放取得文件名； [createImportedMethod](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/store/slices/documentSlice.ts#L227-L250) 去后缀，用相同 Scan 种子开草稿并显示 Imported。样包按钮提供演示名字，不提供包字节。当前单测复现目录归属与种子行为，未测试解析。
- 固定版 [HTTP 方法适配器 205–229](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/services/http/httpServices.ts#L205-L229) 的独立导入方法将 Blob 或字符串作为 multipart 的 `file`、向 `/api/datastorage/method/import` 发送并转换返回 DTO；它无本地解析，不能证明实际包格式、服务端错误映射、目录处理，也不能证明“预览不写库”。
- 固定源树及目标树没有真实 `.wlmx` 样包；目标 Methods 没有此格式解析器/导入预览端点。扩展名、文件名、TouchUI DTO、样品表 CSV 和光谱 `.sp` 都不能代替包格式依据。**格式、版本、内嵌/外链资源标识与兼容策略未知。**
- **阻塞 #49，责任人：** 旧产品方法序列化/DataStorage 负责人提供导出来源版本、可复用正式解析器或格式规范、脱敏正常包（至少有非默认参数、不同方法类型和有/无科学资源）及可复现的错误样例；Methods QA 提供预期 DTO/字段值。按同名不同内容、损坏、未知版本、缺资源、取消和首存验证。预览返回实际字段/单位和诊断，不写正式记录；缺依赖时标记不可用，不能生成 Scan 种子并报告成功。

## 3. 科学资源与执行边界

| 资源 / 责任域 | 已核实范围 | 阻塞和验收 |
| --- | --- | --- |
| 参考谱 — Scientific Data 持有字节，Scientific Processing 使用，Methods 持可复核引用；外部旧格式由格式所有者确认 | 参考 [ReferenceSpectrumDialog](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/processing/ReferenceSpectrumDialog.tsx) 读 CSV/TSV/TXT， [processingChain](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L210-L285) 验 nm/Absorbance（或通用 X/Y）、拒绝缺失数值、非有限值、重复坐标和少于两点；重名显示去重，已有 ID 优先，缺/歧义可报错。`.sp` 在参考端是后端占位。目标 [ISpSpectrumCodec](../../src/Modules/FlowPilot.Modules.ScientificData/Contracts/SpFormat/ISpSpectrumCodec.cs) 与 [ManagedCalculationSpectrumSource](../../src/Hosts/FlowPilot.Server/ScientificCalculationAdapters.cs#L9-L64) 已实现针对指定受管格式的解码及来源/格式校验；不能由此承诺任意厂商或全部历史 `.sp`。 | **#40/#43。** 确认真实来源、允许的格式变体及单位、持久 ID/版本/摘要、引用保护、只读与失效策略。用相同文件名不同内容、窄峰、坏坐标/单位、资源失效、服务重启、历史重放验收；正式运行不得以演示谱代替。 |
| 校正 / 基线 — Measurement/Instrument 确认采集与实际适配，Scientific Data 持有产物，Methods 配置引用 | 参考 [SecondarySections](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/sections/SecondarySections.tsx) 定义来源、100%T/0A、暗基线和有效期界面；能量纵坐标禁用； [documentSlice 301–342](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/store/slices/documentSlice.ts#L301-L342) 的 Save Correction 关闭时清除参考 100%/0% 标志，不是目标校正资源保存/删除。目标 Methods 波长扫描参数无校正资源集成。 | **#36。** 确认设备、配置和模式匹配、有效期时钟、来源版本和失效规则。缺失、不匹配或过期的必需校正需给可解释的阻断；不得静默使用另一个校正。 |
| 标准曲线 — Scientific Processing 持有拟合与 QC 结论，Scientific Data 持有样本/谱等正式证据，Methods 持配置 | 参考 [methodCurves](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/methodCurves.ts#L61-L99) 从标准点/响应计算浏览器预览，检查有限值，无法拟合返回无 fit；Save Calibration 关闭时仅清参考工作台 responses。HTTP [saveCalibration](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/services/http/httpServices.ts#L342-L351) 是客户端适配线索，不是库方法已形成权威曲线。 | **#36/#50 相关。** 明确标准点身份与单位、曲线/系数版本、来源运行和 QC 规则，缺响应/无有效拟合/过期/版本不可用时阻断引用或正式执行；不能用图表预览作实测曲线。 |
| 输出模板 — 外部模板所有者提供权威目录/版本，Reporting 消费 | 参考 [OutputOptionsSection](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/sections/SecondarySections.tsx#L132-L175) 用固定模板名和打印输出频率，另有 Local/HTTP report service 形状；目标 [ReportingModule](../../src/Modules/FlowPilot.Modules.Reporting/Infrastructure/ReportingModule.cs) 为占位， [ReportTemplates](../../src/Integrations/ReportTemplates) 亦无已接通适配器。 [报告架构](../architecture/09-reporting-and-delivery.md) 要求冻结实际模板、依赖和解释/渲染版本。 | **#44。** 模板负责人提供真实目录、模板版本、依赖资源及现有渲染/交付协议。删档、换版、无权限、模板不可下载或历史版本缺失，必须明确错误；同名新模板不得代替旧版。 |
| 算法与公式收藏 — Scientific Processing 持正式算法/公式实际依据，收藏需确认权威用户身份 | 参考 [spectrumEngine](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/spectrumEngine.ts) 和 [processingChain](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts) 是本地参考预览。目标 [ScientificCalculations](../../src/Modules/FlowPilot.Modules.ScientificProcessing/Contracts/ScientificCalculations.cs) 已有冻结处理器/公式/解析器/函数版本合约， [FunctionRegistry](../../src/Modules/FlowPilot.Modules.ScientificProcessing/Infrastructure/FunctionRegistry.cs#L8-L43) 明确划分已注册与计划函数， [ExpressionPipeline](../../src/Modules/FlowPilot.Modules.ScientificProcessing/Infrastructure/ExpressionPipeline.cs#L60-L120) 对冻结依据不可用返回明确失败。 | **#40/#43。** 算法负责人交版本化算子清单、批准的数值向量和容差、单位/插值/端点及错误语义；区分固定参考算法与目标正式函数（例如目标正式 YVal 的采样点规则不自动等同参考预览的插值行为）；缺版本/输入不可执行时不降级。收藏的用户隔离不可用本地浏览器键值来证明。 |
| 设备能力与任务 — Instruments/设备团队持型号、固件、附件与执行证据；Measurement 冻结采集依据；Workflow 绑定固定发布修订 | 参考 [hardwareContracts](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/contracts/hardwareContracts.ts) 和 local services 是离线预设/模拟。目标 [MethodEndpoints](../../src/Hosts/FlowPilot.Server/Endpoints/MethodEndpoints.cs#L10-L18) 实际只暴露 Lambda 35 Peak 方法能力端点； [WorkflowDefinitionRules](../../src/Modules/FlowPilot.Modules.Workflow/Domain/WorkflowDefinitionRules.cs#L281-L313) 与 [MeasurementAcquisitionService](../../src/Modules/FlowPilot.Modules.Measurement/Infrastructure/MeasurementAcquisitionService.cs#L48-L107) 查已发布修订，拒绝未知/未发布后冻结 MethodSnapshot。 [MethodRevisionSelectionApiTests](../../tests/Host.FunctionalTests/MethodRevisionSelectionApiTests.cs) 已覆盖 V1/V2 固定读回的测试代码（本项未跑）。 | **#50，联合 #7。** 提供型号/固件 × 方法类型 × 附件正式版本、适用的型号清单和代表真机/隔离模拟证据。断线、型号/附件不匹配、未知固件/不支持方法、修订不可用分别给原因；标注离线可编辑、模拟执行、正式执行。禁止改走普通 Scan 伪成功。 |

**对公共模型的边界建议（非新接口承诺）：** 先保留 Methods 的版本化配置和可解释的缺失/不可用状态；外部引用只保存权威 ID、修订、用途与实际证据摘要。一旦集成，交由资源所有者解析；保留历史固定依据。不要根据演示数据迁移出新的权威资源模型。状态操作和端点错误契约由相关子项与实际所有者共同确认。

## 4. 复现与下游调度

- 参考版本经 GitHub 固定树校对；本项选取的 42 个证据源文件均通过 Git blob ID 字节核对。目标以固定 `3442d32` 的 548 个已校对跟踪文件为基线。未发出任何生产写入或外部测试请求。
- 可复现的参考单元测试：在固定版依赖安装后运行 `pnpm exec vitest run tests/methodLibrary.test.ts tests/services.test.ts tests/processing.test.ts tests/dtoAdapters.test.ts`，**56/56 通过**。这些测试覆盖参考交互数据模型、模拟/独立 HTTP 形状及文本参考谱/预览行为，不能代替真实资源接入。
- 本地浏览器复现：Chrome for Testing 148.0.7778.97（无头）、1440×900、默认 DPR 1、独立 Vite 监听；使用同一固定版 Playwright 用例，**3/3 通过**：`format.e2e.ts` Approved 方法只读、`processing.e2e.ts` 文本参考谱导入/插入/撤销、`sampleTable.e2e.ts` 本地单格和批量签名弹层的取消/确认、审计展示、一次撤销及双主题双密度。上述签名和审计仍是参考应用的模拟状态。
- 未重跑目标 .NET/真实 PostgreSQL、Product Security、报告服务、受管历史 `.sp` 样包、真实 `.wlmx` 或物理设备，本项也不替代 A1 逐控件视觉验收。
- GitHub #8 的直接下游为 **#36、#40、#43、#44、#46、#49、#50**。这些任务同时还有其他前置：#36/#44/#46/#50 等 #12；#40 等 #38；#43 等 #42；#49 等 #17。可提交本契约基线供 review；只解锁已查实的本地配置/错误显示/版本骨架工作，不把外部依赖未验证当成正式验收。因为 #8 包含真实外部契约/解析器/样例的核实，建议保持开启，待责任方提供证据或产品确认调整范围。受影响子任务、父项 #5 的外部验收均不得仅凭本记录标记通过。
- 建议独立复核：一位 Methods/QA 复核状态和错误矩阵，一位 Product Security 或科学资源负责人复核各自权威契约；实际责任人尚未在仓库资料中得到确认。
