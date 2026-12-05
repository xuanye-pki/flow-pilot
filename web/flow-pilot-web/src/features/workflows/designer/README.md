# Chianti 工作流设计器

运行 `pnpm --dir web/flow-pilot-web dev`，打开[工作台](http://127.0.0.1:5173/)，在活动栏点击「工作流设计器」。工作台从 Server 读取 Chianti 草稿。「保存草稿」记录节点、参数、控制边、数据绑定和画布位置。刷新后重开文档可接着编辑。关闭有更改的文档时可保存或放弃。

「校验定义」将当前工作副本交给 Server 校验。保存后可以「发布修订」，Server 会再次校验并冻结执行顺序、精确节点版本、参数及数据绑定。发布后可继续修改草稿。如果另一页面已保存新版本，原页面会提示版本冲突并保留本地修改。

[离线入口](http://127.0.0.1:5173/?demo=workflow)提供会话内的编辑演示。定义契约见 [workflowSchema.ts](workflowSchema.ts)，服务端责任见[工作流定义与运行责任](../../../../../../docs/architecture/05-workflow-and-measurement.md#定义发布修订与可信节点)。
