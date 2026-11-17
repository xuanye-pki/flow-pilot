# UV-Vis 工作流引擎 ER 图

这是基于[工作流需求报告 §5](uvvis_workflow_market_requirements_report.md#5-新方案技术实现路径)和附录 B 的 **MVP 建议逻辑模型**。`PK`、`FK` 表示逻辑键，图中的实体不要求逐个建表。

## 发布定义：一次运行从哪份流程开始

```mermaid
erDiagram
    APPLICATION_PACKAGE ||..o{ APPLICATION_PACKAGE_VERSION : "发布"
    APPLICATION_PACKAGE_VERSION ||--|| WORKFLOW_DEFINITION : "冻结"
    WORKFLOW_DEFINITION ||--|{ STEP_DEFINITION : "包含步骤"
    WORKFLOW_DEFINITION ||--o{ TRANSITION_DEFINITION : "包含跳转"
    STEP_DEFINITION ||..o{ TRANSITION_DEFINITION : "起点"
    STEP_DEFINITION ||..o{ TRANSITION_DEFINITION : "终点"

    APPLICATION_PACKAGE {
        string package_id PK
        string name
    }
    APPLICATION_PACKAGE_VERSION {
        string package_version_id PK
        string package_id FK
        string version
        string package_hash
        json dependency_manifest "锁定方法、页面、公式和报告模板版本"
        datetime published_at_utc
    }
    WORKFLOW_DEFINITION {
        string package_version_id PK, FK
        string schema_version
        string start_step_id "引用本定义内的步骤"
    }
    STEP_DEFINITION {
        string package_version_id PK, FK
        string step_id PK
        string kind
        string recovery_policy
        json config "步骤配置和资源引用"
    }
    TRANSITION_DEFINITION {
        string package_version_id PK, FK
        string transition_id PK
        string from_step_id FK
        string to_step_id FK
        string condition_ref "无条件时可空"
    }
```

- `package_id + version` 唯一。MVP 每个已发布包版本冻结一份流程定义；步骤和跳转可保存在同一份不可变 DSL 中。
- 步骤 ID 在包版本内唯一。入口、起点和终点都必须引用同一版本内的步骤；终止步骤没有出边。

## 运行记录：执行、恢复与追溯

```mermaid
erDiagram
    APPLICATION_PACKAGE_VERSION ||..o{ WORKFLOW_INSTANCE : "固定运行版本"
    WORKFLOW_INSTANCE ||..o{ STEP_ATTEMPT : "记录步骤尝试"
    WORKFLOW_INSTANCE ||..o{ WORKFLOW_EVENT : "追加事件"
    STEP_ATTEMPT |o..o{ WORKFLOW_EVENT : "关联步骤事件"
    WORKFLOW_INSTANCE ||..o{ ARTIFACT : "保留工件"
    STEP_ATTEMPT |o..o{ ARTIFACT : "产出步骤工件"
    ARTIFACT ||--o{ ARTIFACT_LINEAGE : "作为派生工件"
    ARTIFACT ||--o{ ARTIFACT_LINEAGE : "作为来源工件"

    APPLICATION_PACKAGE_VERSION {
        string package_version_id PK
        string package_hash
    }
    WORKFLOW_INSTANCE {
        string instance_id PK
        string package_version_id FK
        string sample_set_ref
        string operator_ref
        string status
        string active_step_id "可空，引用运行版本内的步骤"
        int state_revision
        json context_snapshot
    }
    STEP_ATTEMPT {
        string attempt_id PK
        string instance_id FK
        string step_id "引用实例所固定版本内的步骤"
        int attempt_number
        string state
        string external_operation_ref "外部操作引用，可空"
        datetime committed_at_utc "提交前为空"
    }
    WORKFLOW_EVENT {
        string event_id PK
        string instance_id FK
        string attempt_id FK "实例级事件可空"
        int sequence_no
        string event_type
        string idempotency_key "状态推进时必填"
        string actor_ref
        datetime occurred_at_utc
        json payload
    }
    ARTIFACT {
        string artifact_id PK
        string instance_id FK
        string attempt_id FK "实例级工件可空"
        string kind "原始光谱、校准模型、结果或报告"
        string storage_ref
        string content_hash
        json provenance "样品及所用方法、公式等版本信息"
    }
    ARTIFACT_LINEAGE {
        string derived_artifact_id PK, FK
        string source_artifact_id PK, FK
    }
```

- 实例始终引用启动时的发布版本。事件与工件关联步骤尝试时，该尝试必须属于同一运行实例。
- 每次尝试独立留痕，`instance_id + step_id + attempt_number` 唯一。事件只追加，`instance_id + sequence_no` 唯一；提交状态推进时对同一实例内的幂等键去重，并与实例状态更新在同一事务中完成。
- 工件内容保持不可变。通过 `ARTIFACT_LINEAGE`，报告可沿派生关系追到结果、校准模型及原始光谱。

### 与仪器操作层的边界

引擎在调用测量前，将外部操作引用保存到 `StepAttempt`，并用同一引用提交或查询操作。仪器操作层按该引用去重，管理 `InstrumentSession` 和设备独占租约，在发送物理命令前持久化 `CommandIntent`，并保存收到的 `CommandReceipt`。一次测量操作可以涉及多条设备命令。

引擎根据操作层返回的状态推进流程，确认测量成功且结果已保存后才提交步骤完成。断连或重启时，先按原引用查询。如果仍无法确定命令的执行结果，流程进入 `Uncertain`，按恢复策略等待确认。确认需要复测时，引擎创建新的 `StepAttempt` 和外部操作引用。
