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
use exact expected displayed values for the listed simple vectors. A floating-point
midpoint may differ by one displayed quantum **per rounding** from JavaScript binary
formatting; a later multiplication can amplify that difference. This is not an approved
tolerance for formal calculations. Running the pinned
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
  The same seven named synthetic refusal vectors drive the pure kernel and the
  restarted HTTP path: zero and below-minimum scalar divisors, spectrum division,
  absent Difference reference, X- and Y-unit mismatches, and an endpoint outside epsilon.
  The HTTP path preserves raw points and returns an issue at the exact step,
  with neither derived output nor reference-use evidence. Separate storage
  cases cover a missing digest, missing acquisition, wrong artifact/format/digest,
  and an isolated damaged file. They do not exercise production custody.
  Run with `scripts/check-postgres.sh` or an equivalent isolated local PostgreSQL
  harness providing the exact fresh `*_spectral_preview` database.
- Preview remains separate from publishing, instrument execution, file parsing,
  batch acquisition mapping, and approved scientific result generation.

### Ordered chain with two sealed references

The shared fixture also uses two references with the same display label and different immutable
artifact IDs and digests. On the descending sample grid (220, 210, 200 nm), the chain
`(Sample − 2 × Reference 1) × 2 − Reference 2` gives `[5.75, 3, 2.25] A`. Previewing
through the multiply step gives `[6, 4, 4] A` and only the first reference's evidence.
Moving the second reference subtraction before the multiply and the first after it changes
the result to `[8.5, 4, 1.5] A`. These exact displayed values also follow from invoking
the pinned UV-Touch step engine with the same three input traces.

In the guarded restart test, a stale pin at the last step does not affect the earlier
prefix; final-chain preview rejects at that step with the original spectrum and no
derived output or successful reference evidence. A new Server reads back the saved
step order, IDs and both full pins from the original processing revision and repeats
the result, with all three sealed files byte-identical. These are one-sample
storage and calculation fixtures, not sample-row alignment, production custody,
or acquisition evidence.

A Chromium comparison also used identical aligned inputs from a 141-point Scan UI
fixture. The managed .sp carries IEEE binary64 ordinates and coordinates and the
recorded-browser response reproduced the raw point array exactly. At 210.1429 nm,
the first aligned reference is 1.00715 A in Flow and 1.00714 A in pinned UV-Touch.
The subtraction factor ×2 and the following scalar ×2 turn that one-quantum difference
into 0.00004 A, the maximum observed for both prefix and final output on this
fixture. As a conservative fixture check, each independent five-place rounding
can contribute one quantum: the prefix bound is `2 × (2 + 1) + 1 = 7` quanta
and final adds at most two (last reference alignment and output rounding).
This documents the observed preview difference only; it adds no runtime or
formal-calculation tolerance.

### 浏览更早的参考谱

参考谱浏览器按原始记录翻页：每批 50 条，再从该批中筛出已完成、有完整覆盖和托管文件的候选。当前批为空仍可继续加载；关闭或切走会取消正在读取的请求，读取失败可重试同一条。只有选择并确认后才更新原引用，格式、版本与摘要仍由现有校验检查。主谱预览入口的最近记录列表不变。

服务端对相同时间戳用采集 UUID 排序。本列表不冻结采集数据库：浏览期间新建或移除记录可能改变页边界，界面按采集 UUID 去重，最终引用始终重新核对所选源。
