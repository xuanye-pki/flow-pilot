# Chianti 单样品回放验收

2026-12-01 在 Windows 开发环境验收 [Issue #44](https://github.com/xuanye-pki/flow-pilot/issues/44)。Server 和 DeviceHost 通过 UDS 连接，使用 PostgreSQL 17.12、专用模拟器 `SIM-CHIANTI-0001` 和 Chianti 1 的 `absorbance_reconstructed` [合成夹具](../../tests/fixtures/wine-analysis/README.md)。浏览器环境启用了 Windows 开发存储发布开关，使用了与自动化测试分开的数据库。

## 浏览器回放

1. 查看四步草稿和色强输入绑定，显式发布版本 1，录入并选择 `W-044 / Chianti 1`。
2. 启动后观察制样等待和待办原因。以 `Replay operator` 确认后，浏览器显示扫描开始，随后结果历史出现一条登记。
3. 打开登记，核对相同的样品、运行、工作流版本和制样确认。采集链接打开 S1 记录，显示已完成、全覆盖、401 点，并关联同一份原谱。
4. 结果页原谱链接返回 HTTP 200、`.sp` 附件名和 SHA-256。浏览器自动化保存附件时未生成文件，因此在结果页浏览器上下文读取同一链接的响应字节，保存后核对哈希并用独立 Python 解析复算。

| 核对项 | 实际证据 |
| --- | --- |
| 工作流版本 | `f6eda8c3-4bd5-4061-9359-be2c1ee42716` |
| 样品 ID | `06b025cf-6c81-4729-aade-6f517d867327` |
| 运行 ID | `730f6caa-15d6-4895-81ed-bccdd8b94b1b` |
| 采集 ID | `3b3e2bb1-2277-4681-9c12-290a49e05378` |
| 原谱 ID | `47280f10-6835-4940-bd5c-c959aafce0ef` |
| 计算 ID | `d0172fc6-baf3-455f-a194-af5214d76240` |
| 原谱 SHA-256 | `c67d896f0fbcc2330fe830e80ed2931e6dfeb989666121b0c5353680401c9902` |
| 原谱坐标 | 780→380 nm，间隔 1 nm，401 点 |
| 实际计算参数 | 2 mm，420、520、620 nm，`wine-colour-intensity/v1` |
| 未舍入登记值 | `7.6999999798964485` |
| 原谱独立复算值 | `7.6999999798964485` |

两值与 `7.7` 的绝对误差约为 `2.01e-8`，两值的绝对差为 `0`，均满足 `1e-5` 容差。PostgreSQL 查询得到 1 条样品、1 条已完成运行和 1 条专业计算。浏览器快照、截图、原谱和复算脚本保存在本地 `artifacts/issue-44/`。

## PostgreSQL 自动化回归

使用 `FLOWPILOT_TEST_POSTGRES` 指向独立的测试库执行以下命令。

```powershell
dotnet test tests/Host.FunctionalTests/Host.FunctionalTests.csproj --no-restore --filter FullyQualifiedName~ChiantiReplayPublishesRunsAndRegistersOneResultFromTheDownloadedSpectrum --logger 'console;verbosity=detailed' --logger trx --results-directory artifacts/issue-44/target
```

测试执行了真实 PostgreSQL、DeviceHost 和模拟器路径，结果为 1 通过、0 跳过。TRX 包含输出 `PostgreSQL Chianti replay executed. Registered=7.6999999798964485, recomputed=7.6999999798964485, points=401.`。

本次验收覆盖模拟器正常路径。真机、Windows 目标存储持久性及故障恢复属于独立验收范围。
