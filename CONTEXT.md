# Flow Pilot

面向浏览器端的紫外可见（UV/Vis）分光光度计工作站应用，包含工作流编排、样品与方法管理、受控仪器采集、科学数据处理与报告交付。核心业务架构详见 `docs/architecture/`；本文件维护设计演进中已收敛的领域词汇。

## 仪器与采集协议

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
