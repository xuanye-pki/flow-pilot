# F6 · 记录光谱的转换、插值与峰表预览（#41）

录制光谱的离线预览已接到 F4/#40 同一个入口及方法编辑器；不另建处理链、正式计算、设备采集或报告。仅接通可验证的保存波长谱（A、%T），不代表六类方法的正式执行。

| 算子 | 预览范围 |
| --- | --- |
| Convert X | nm、cm⁻¹、µm、Å；目标单位和 0.0001–10000 的间隔。转换后坐标按升序，按目标单位重采样，保留右端点；目标相同为原样返回。 |
| Convert Y | A ↔ %T；只变 Y，不调换或重新采样 X。公式域：A −2–5、%T 0.01–10000；超过范围明确拒绝、不夹值。两方向域有意不同，例如 A=5 可得到 0.001%T，但该结果不支持逆向转换。 |
| Interpolate | 当前 X 轴的两端点和间隔；允许逆向填写，输出按升序。间隔 0.01–1000 且不超过区间；两端点必须不同且在谱的范围内。最多在 10⁻⁶ 内吸附已存在的端点，不外推。 |
| Peak Table | 用该步骤的曲线及单位，不改变谱。阈值只筛峰（A 0.00001–10、%T 0.00001–100）；选峰/谷、区间、当前网格点/二次估计、全部/前 1–199 条。峰先、谷后，各自 Y 降序，同值维持输入顺序。之后的转换不得重新标记峰表单位。 |

证据：固定版 [processingChain.ts:523–561](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L523-L561)、[spectrumEngine.ts:293–319](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/spectrumEngine.ts#L293-L319)、[379–409](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/spectrumEngine.ts#L379-L409)、[722–855](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/spectrumEngine.ts#L722-L855)。X/Y 的参考版 4/5 位小数只用于显示对照，不用于反馈给后续计算；原始和处理后的坐标、精确终点及 Y 不为显示取整。峰排序使用实际 Y，选中位置使用实际 X；标签即使相同，也不能改变点身份。15 个数值案例由固定源纯函数在 V8 计算得到，C# 对显示投影逐值核对，并另外测试高精度坐标、组成的有效区间以及实际峰点不被格式化挪动。后续 UI 读取同一组参考显示向量，非 A3 官方科学容差。

明确区别：仅接受真实名为 Spectrum 的记录数据组及实际 nm/A/%T 单位，不用 Image、EventMarker 或“第一个组”替代。无数据、非法域、重复坐标和区间外明确失败；需要超过 10,001 点时不偷偷放大间隔。二次估计只适用于均匀邻点；估计落到检索窗外则保留并标明原网格点。任何已重采样的网格仍是派生，不能照搬 “Return actual data point” 的含混文案。不得把 Energy/Unknown 推测、未验证反射率、时间、温度或正式结果算作通过。

## 接入与边界

1. **来源证明**：ScientificDataAcquisitionPortAdapter.ReadArtifactSpectrumAsync 在没有 Spectrum 时可选第一个组。变换预览复用 #40 的 Scientific Data 所有者来核验密封内容，只接受确认为 Spectrum 的命名组、匹配的采集/操作/仪器元数据、原生波长和 A/%T；不改变原谱读取、下载或非变换预览的原有行为。禁止时间及温度方法把波长原谱当成对应输入。
2. **沿用 F4 单入口**：保留 /api/methods/processing-preview 的原 raw/xUnit/yUnit。现有处理循环在 4 个 case 使用本内核，F4 下游读取当前网格，#40 原网格及参考来源保持不变，物理 ConvertY/峰阈值拒绝导数尺度。增加输出轴标签、派生来源标记、峰表快照和不重叠的理由；不要复用旧客户端的 derivative 专用文字。任何错误不把部分结果显示为最终结果。无需通用 pipeline 框架。
3. **持久化**：保留 F3 旧参数 unit/delta/threshold、修订及步 ID；不自动补写历史链。Interpolate 在稿件保存区间；Peak Table 使用该步单位与阈值、独立检测开关和 X/Y 小数位。峰表专用参数上限放宽；旧值不补写。显著位和独立阈值见下文。现有启用处理链的发布阻断继续保持。
4. **界面**：原谱保留采集单位与下载，派生谱标明 Derived preview。表头为 # / Type / Abscissa (unit) / Ordinate (unit)，格式精度不修改原始数据或峰记录。点选、Enter、Space 高亮对应步骤的曲线，Clear 清除；后续单位不一致时不在错图上标记。少于五点时告诉用户不可检测，区别于有足够数据但零匹配。UI 参考：[参数](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/processing/ProcessingStepParams.tsx#L667-L1035)、[峰表](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/components/workbench/processing/ProcessingPreviewPane.tsx#L593-L674)。
5. **验证**：托管原谱测试夹具由真实 Scientific Data 密封；隔离 PostgreSQL 和 Server 重启后，顺序、步 ID、参数、范围和预览相同，原始文件字节不变、无正式计算记录。直接 API 验证越界、导数/参考混合拒绝和非波长操作来源拒绝；纯测试覆盖错误组名/单位和缺失/超预算。Chromium 在 1280×800 和 1440×900 上通过编辑、保存、用键盘高亮精确峰位置和重启后重开。未取得 A3 正式数值、真实格式、物理硬件或报告证据，均不开放。

### 峰表显示精度补齐

检测结果的坐标与数值保持完整。只在峰表渲染时，对 X／Y 分别选择小数位（0–15）或有效数字（1–15）。旧草稿仍按 X 1／Y 4 位小数；初次选择有效数字为 4，同轴切换不会覆盖另一模式的设置。有效数字遵循固定参考 `processingChain.ts:902–909`：原生 `toPrecision` 后转数值再转字符串，故不保留补齐的尾零，也不替换小数点。显示相同的两行仍使用各自原始坐标高亮，后续转换不会重新标记其单位。

设置随现有峰表步骤保存在方法草稿，不替换旧键，也不会自动补写至旧草稿。服务端仅在该轴启用有效数字时返回该轴的显示精度；旧预览响应字段和峰结果数据不变。测试使用仓库已有的合成重建红酒 Chianti 1（不是原始仪器实测文件），由现有拥有者在隔离环境密封并复验。检测阈值、位置估算、排序、光谱文件和正式执行边界不变。

### 拒绝路径共享夹具

`tests/fixtures/spectral-transform-preview.json` 另包含真实现有策略的四个共享拒绝案例，不把它们标成固定参考的负向输出：

- 有密封数据但是真实秒轴：领域拒绝非波长来源，HTTP 前置门返回 422，不给出原谱或派生谱。
- A=5.01 转 %T、插值端点超过真实区间：已验证原谱可正常读取；HTTP 200 的问题对象返回具体步骤标识，只保留原谱，不返回输出或峰表。外推样例比约定的端点吸附容差再多 10⁻⁶，非调整容差。
- 记录不存在：HTTP 404，没有原谱、峰表或派生补值，不进入算子。

科学测试消费候选实际可运行的领域输入；Server 通过隔离 PostgreSQL 和已有密封夹具核对真实状态、诊断、坐标与原谱；前端组件用相同夹具验证响应如何呈现，不用模拟层冒充数值验证。以上拒绝夹具不涵盖非波长预览的支持，也不作为独立双阈值的验收。


### 独立 A／%T 峰阈值

Scan 的峰表参数可显式选择 **Use separate A and %T thresholds**。初值为 0.1 A、1 %T；两项必填，按照各自范围精确验证，不根据旧值或原谱单位推断。旧 `threshold` 原文保留并显示为未使用。算法在峰表执行位置读取当时的 A 或 %T 单位，后续转换不改变峰表。没有主动启用的旧草稿及历史版本继续使用原有单阈值。

独立阈值仅支持草稿和记录光谱预览，即使停用峰表也不允许正式发布。兼容协商使用 `X-FlowPilot-Peak-Thresholds: 1`，新客户端必须核对响应确认，不能把旧 Server 的 HTTP 200 当作支持证明。旧客户端不得覆盖已有成对阈值的草稿、读取其配置或从该版本复制时静默丢弃阈值。新版本可显式删除峰表；如需复制，应先保留成对阈值，再在副本中删除。同名旧方法和旧修订不自动迁移。

部署边界：启用后，不允许以旧 Server 二进制写入已存在成对阈值的数据库；确需回退应回到启用前的数据库快照。这个限制与拒绝旧客户端覆盖新 Server 的写入保护是两回事。没有扩大真实设备、非波长、正式报告或正式计算能力。

### Time Drive 草稿的 Convert X 选项

固定参考：[Time Drive 时间单位](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L570-L578)、[前序步骤](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L609-L627)、[新增步骤默认值](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/processingChain.ts#L747-L757)。

Time Drive 的 Convert X 仅列出 s、min、h。新步骤沿用已有的采集时长显示单位，及插入位置之前已启用且单位明确的 Convert X 步骤；当前单位为 s 时初始化 min / 0.1，当前为 min 或 h 时初始化 h / 0.001。前序轴单位未知或留有不兼容的旧值时不推断。旧草稿中的非时间单位原样显示为不支持，不因改名、挪动或普通保存被替换；主动选择时间单位才重新填入该单位默认间隔。

这仅是 Time Drive 草稿编辑范围，不启用时间轴记录谱预览或执行，不修改 Scan、Thermal Denaturation 或 Interpolate。
