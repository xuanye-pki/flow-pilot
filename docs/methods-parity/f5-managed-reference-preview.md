# F5: Arithmetic and Difference with a sealed managed reference

Status: offline preview and draft persistence only. Reference: Spectrum UV
[`95cca4f`](https://github.com/xuanye/spectrum-uv/tree/95cca4f6bfed288b2c152949bcd5c37f76421658),
especially [arithmetic and difference](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/spectrumEngine.ts#L599-L720)
and [linear lookup](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts#L1424-L1462).
See [A3](a3-external-contracts.md) for unverified external contracts.

| Behavior | Implemented preview | Boundary |
| --- | --- | --- |
| Arithmetic, constant | Sample first; add/subtract and multiply/divide by a validated scalar. Result keeps the sample axis. | A zero divisor is an explicit error. Unary operators are not enabled. |
| Arithmetic, spectrum | Sample + reference or sample − reference, in that order, on the sample grid. | Spectrum multiplication/division are not offered: output units are not verified. In particular, the reference app leaves the sample unchanged at a near-zero spectrum divisor; this implementation rejects spectrum division rather than reporting unchanged data as a result. |
| Difference | Sample − factor × reference. Manual range 0.0001–10,000. Auto factor is the least-squares dot product divided by reference energy, clipped to 0.1–5; reference energy ≤ 1e−9 uses factor 1 as in the pinned preview. | One sealed sample acquisition per preview. No target batch science or cross-row authority is inferred. |
| Alignment and units | A sealed reference is linearly aligned without extrapolation; 1e−6 absolute endpoint epsilon (nm). Both grids must be finite, strictly monotone, unique, and complete. Accept matching nm + Absorbance (A/Abs aliases) or nm + %T, no conversions. Sample X/order do not change. | Derived y-scale and unverified units explicitly reject combining a reference. A later operator cannot turn a failed prefix into a valid output. |
| Exact reference | The existing acquisition artifact-info lookup yields the artifact ID (immutable artifact version), format and SHA-256; the draft stores these plus the acquisition ID. F3 already includes pinned parameters in the immutable processing revision. The server checks the owner, sealed point count, format, expected hash, bytes, and encoded acquisition/operation IDs before decoding points. | No display-name resolution, mock fallback, staged data or external file imports. Missing/changed/corrupt pins cannot execute; the draft remains editable. Same local access boundary as F4, not a production authorization or retention certification. |

Reference ordinates and final ordinates round to five places, matching the pinned
preview precision; [golden cases](../../tests/fixtures/spectral-reference-preview.json)
use exact expected displayed values for the listed simple vectors. Floating-point
midpoint cases may differ by one displayed quantum from JavaScript binary formatting;
this is not an approved tolerance for formal calculations. Running the pinned
linear lookup with reference points (1100, 0) and (1200, 10000) returns the
endpoint values for queries 1099.9999995 and 1200.0000005. At the represented
epsilon boundaries 1099.999999 and 1200.000001, the binary subtraction lands just
above the clamp check; the legacy code displays −0.0001 and 10000.0001.
This observed rounding edge is not an extrapolation requirement.
The pure test applies the
same reference independently to two caller-supplied identities, not an assertion of
real batch identity or Equation vector alignment (#42).

- Scientific fixtures: `dotnet test tests/ScientificProcessing.Tests/ScientificProcessing.Tests.csproj --filter FullyQualifiedName~Spectral`.
- The guarded F4 restart acceptance now also seals a separate reference through
  Scientific Data within the same isolated database. It verifies a saved processing
  revision, output and pin after restarting ASP.NET, missing/changed/damaged input
  rejection, unchanged original file bytes, and no formal calculation writes.
  The same six named synthetic refusal vectors drive the pure kernel and the
  restarted HTTP path: zero and below-minimum scalar divisors, spectrum division,
  absent Difference reference, X-unit mismatch, and an endpoint outside epsilon.
  The HTTP path preserves raw points and returns an issue at the exact step,
  with neither derived output nor reference-use evidence. Separate storage
  cases cover a missing digest, missing acquisition, wrong artifact/format/digest,
  and an isolated damaged file. They do not exercise production custody.
  Run with `scripts/check-postgres.sh` or an equivalent isolated local PostgreSQL
  harness providing the exact fresh `*_spectral_preview` database.
- Preview remains separate from publishing, instrument execution, file parsing,
  batch acquisition mapping, and approved scientific result generation.

### 浏览更早的参考谱

参考谱浏览器按原始记录翻页：每批 50 条，再从该批中筛出已完成、有完整覆盖和托管文件的候选。当前批为空仍可继续加载；关闭或切走会取消正在读取的请求，读取失败可重试同一条。只有选择并确认后才更新原引用，格式、版本与摘要仍由现有校验检查。主谱预览入口的最近记录列表不变。

服务端对相同时间戳用采集 UUID 排序。本列表不冻结采集数据库：浏览期间新建或移除记录可能改变页边界，界面按采集 UUID 去重，最终引用始终重新核对所选源。
