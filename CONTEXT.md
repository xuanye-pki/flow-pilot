# Flow Pilot

面向浏览器端的紫外可见（UV/Vis）分光光度计工作站应用，包含工作流编排、样品与方法管理、受控仪器采集、科学数据处理与报告交付。核心业务架构详见 `docs/architecture/`；本文件维护设计演进中已收敛的领域词汇。

## 仪器与采集协议

**Registered Instrument（已登记仪器）**：
工作站中已保存仪器资料、可供操作员选择的一台实体仪器。仪器离线时仍保留登记身份，以便追溯历次测量。

**Current Instrument（当前仪器）**：
操作员为工作站当前测量选定的已登记仪器。连续测量可沿用这项选择。扫描前须核验实际连接的硬件身份和排他控制权。

**Phoenix Mainboard（Phoenix 主板）**:
紫外可见分光光度计的核心控制单元，通过单一二进制帧通信通道承载光源、光学电机、采集控制以及嵌入式附件的转发指令。
_Avoid_: Instrument（泛指整机与业务聚合）、DeviceHost（宿主机侧受控执行进程）

**Linear Cell Changer（线性池架）**:
挂载于 Phoenix 主板内部、共用主板二进制通信通道的嵌入式多槽位比色皿切换附件；与 Legacy AutoSampler 在同一台仪器上互斥，不会同时安装使用。
_Avoid_: AutoSampler、Legacy Accessory、通用“Accessory”

**Legacy AutoSampler（传统自动进样器）**:
独立于 Phoenix 主板通信通道的外部自动进样附件，拥有独立的三轴定位机构、蠕动泵以及独立文本指令通信通道；与 Linear Cell Changer 在同一台仪器上互斥，不会同时使用。
_Avoid_: Linear Cell Changer、Cell Changer

**Exclusive Controller（排他控制者）**:
同一时刻唯一持有某台 Phoenix 主板登录控制权的客户端会话，有权执行写配置、电机控制与采集指令；与只读查询或访客读点会话区分。
_Avoid_: Connection（单条网络连接不等于控制权）

**Optical Self-Check（开机光学校准）**:
仪器开机或未校准状态下执行的光学自检与寻峰校准流程，用于确定光栅零级光偏移、光源强度、氘灯特征峰校准系数及暗电流基线。
_Avoid_: Routine Scan（常规样品测量）

**Passive Scan（被动扫描）**:
常规样品测量的主采集模式：上位机发起扫描后由仪器在内部缓冲区持续采样，上位机按采样序号主动轮询读取数据块直至采集结束。
_Avoid_: Active Scan、实时推送扫描

**Active Scan（主动扫描）**:
仪器在收到扫描指令后主动连续向客户端推送分块数据帧的采集模式；当前仅用于仪器自检与校准流程，不作为常规样品测量模式。
_Avoid_: Passive Scan

## 受控执行与原谱交接

**DeviceHostId（受管宿主身份）**:
由管理员登记并授权的受管设备执行宿主的稳定身份，不随进程重启或通信重连改变；与单次进程的 `HostSession` 及仪器的真实硬件身份分别管理。
_Avoid_: HostSessionId、HardwareIdentity、网络地址

**HostSession（宿主机执行会话）**:
`DeviceHost` 单次进程生命周期内建立的可信执行会话身份（伴随单调递增的宿主机代次）；重启后必须生成新会话，旧会话不得再受理新的普通采集或控制命令。
_Avoid_: Connection（单条仪器网络连接属于 `ConnectionSession`，不等于宿主机进程会话）

**ConnectionSession（仪器排他连接会话）**:
`DeviceHost` 与某台 `Phoenix Mainboard` 之间单次 TCP 连接并完成 `Exclusive Controller` 登录、硬件身份核验后建立的排他控制会话；每次仪器断连重连或人工重建会话都会产生新的连接会话，使旧会话下签发的普通扫描许可失效。
_Avoid_: HostSession（宿主机进程会话）、AccessSession（Server 与 DeviceHost 之间的控制接入会话）

**AccessSession（受管接入会话）**:
`DeviceHost` 主动接入 `FlowPilot.Server` 并通过控制流握手鉴别后建立的单次有效通信接入会话；控制流或原谱流失效重连会建立新的接入会话，使旧接入会话下签发的普通扫描许可失效，但不改变宿主机进程会话或仪器连接会话。
_Avoid_: HostSession、ConnectionSession、DeviceHostId

**Command Journal（调用前命令日志）**:
`DeviceHost` 针对物理指令保存的原操作意图、语义摘要与可能调用窗口记录，是去重、冲突识别与 `Unknown` 核对的证据；普通写/采集指令依赖调用前已耐久保存的记录。
_Avoid_: Audit Log（审计日志）、Application Log（运行日志）

**Spool（原谱暂存区）**:
`DeviceHost` 本地用于可靠暂存已从仪器读回但尚未获得 Server 持久化确认的原始光谱数据块区域；在收到对应精确范围的 `Durable ACK` 前承担唯一副本保全责任。
_Avoid_: Cache（缓存可随时丢弃，Spool 不可随意丢弃）

**Durable ACK（持久化确认回执）**:
Server 在完成所声明数据范围的受管文件耐久写入、摘要与覆盖核验及 PostgreSQL 元数据提交之后，向 `DeviceHost` 返回的精确范围确认凭证；仅覆盖已确认块，不代表整次采集完整，是 `DeviceHost` 清理对应本地暂存副本的唯一合法前提。
_Avoid_: Transport ACK（传输层应答）、Receive ACK（仅收到内存字节不等于持久化确认）

## 科学数据提交与门禁确认

**CommitOperation（科学内容提交操作）**:
以稳定幂等键标识的一次科学内容接收、分块暂存、不可变正式文件发布与恢复对账操作，是暂存清理与正式发布互斥仲裁的唯一权威边界。
_Avoid_: FileUpload（普通文件上传）、SaveJob（通用保存任务）

**Artifact（正式科学制品）**:
经 `CommitOperation` 校验并原子发布后在 Server 登记的不可变正式科学内容实体（如原始光谱文件），在首发中仅追加、禁止普通删除或覆盖。
_Avoid_: TempFile（临时文件）、StagingFile（暂存文件）、Preview（非权威预览）

**Scan Recovery Reconciliation（扫描恢复对账）**:
故障后核对原扫描责任、可靠原谱交接、当前仪器安全及旧执行隔离证据，以判定能否受理新的独立扫描及是否仍需操作员处置。
_Avoid_: Scan Resumption（原扫描续扫）、Technical Confirmation（人工处置事实）

**PreSecurityTechnicalConfirmation（安全集成前技术确认）**:
在既有产品安全系统（EXT-01）尚未接入的早期切片中，操作员在对账后对恢复测量受理作出的持久化技术确认。它记录对应恢复事项的处置，不判定原扫描的历史结果。
_Avoid_: ElectronicSignature（电子签名）、AuditApproval（正式合规审批）

## 工作流定义与样品准备

**WorkflowDefinition（工作流定义）**：
一套分析流程的稳定身份。它可有多个修订，不等于某一次执行。

**WorkflowDefinitionRevision（工作流定义修订）**：
某一版分析流程的完整步骤、控制顺序和数据绑定。发布后的修订固定不变，不等于设计器当前草稿。

**Fixed Acquisition Method Binding（固定采集方法绑定）**：
采集步骤对一个确切的已发布采集方法修订的引用。它是采集前选定的依据，不等于记录一次实际采集参数的 `MethodSnapshot`。
_Avoid_: 最新方法、实测方法快照

**Sample Preparation Confirmation（制样确认）**：
操作员确认已按指引为指定样品完成准备的业务事实。确认本身不创建新样品，也不建立样品派生关系。
_Avoid_: 样品派生

**Data Binding（数据绑定）**：
工作流中明确指定某个步骤输入来自哪个上游步骤的哪个输出。控制边表达先后顺序，不能代替数据绑定。

**Processing Configuration Revision（处理配置修订）**：
一版可供数据处理步骤选择的科学处理配置。它不同于采集方法修订，也不同于记录某次正式计算实际依据的 `ProcessingConfigSnapshot`。

**Result Registration（结果登记）**：
把工作流指定的正式计算结果关联到本次样品分析记录。必需结果未齐时不完成登记，但已形成的正式计算结果和原谱仍然保留。
_Avoid_: 正式报告、电子签名
