# F7 · Equation 的离线数值预览

这是 [#42](https://github.com/xuanye/flow-pilot/issues/42) 的数值子集，参考 [Spectrum UV 固定版本的注册表与 Math 分支](https://github.com/xuanye/spectrum-uv/blob/95cca4f6bfed288b2c152949bcd5c37f76421658/src/utils/equationEngine.ts)。函数目录保留 47 个名称，离线数值预览现可使用其中 24 个；目录区分可用和不可用的签名。不是完整 #42 或 Equation Studio。

- 新增圆函数 Sin/Cos/Tan、反圆函数 Asin/Acos/Atan、双曲函数 Sinh/Cosh/Tanh、反双曲函数 Asinh/Acosh/Atanh，以及四象限 Atan2。角度一律为弧度，参数顺序为 Atan2(y, x)。这套预览把数学角度作为无量纲数，不做显式单位或角度换算。
- Asin/Acos 接受闭区间 [-1, 1]；Acosh 接受 ≥1；Atanh 接受开区间 (-1, 1)。非法域或溢出保留错误原因以及函数名称位置，不当成零，不和缺失样品混在一起。
- Atan2 沿用按稳定样品 ID 对齐、域校验和标量广播，缺失项不补零。正零和负零在负 X 轴导致不同结果，客户端仅在这个预览请求的已验证数值位置保留两者；公式和标签仍按普通 JSON 转义。预览值不会被保存。
- 光谱、谱向量、重复聚合、标签绑定、MetaD 和 Yval 不开放；不调用设备、不作为正式结果，不修改 Workflow V1 的解释器、函数版本或精确 YVal。独立验证采用确定性数值向量和隔离 PostgreSQL/浏览器，不代表真机或算法责任人的验收。
