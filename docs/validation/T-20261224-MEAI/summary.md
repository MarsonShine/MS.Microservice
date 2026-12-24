# Microsoft.Extensions.AI 分阶段验收

## P0　冻结行为和调用方

2026-12-24。源码基线 `effe9711b584808334daa8154792fde7a5cb4c79`，Windows .NET SDK 11.0.101，Release / net11.0。对照的生产源码和依赖没有变更。协议数据只使用合成消息、离线处理器和测试凭据。以下路径相对仓库根下的 `artifacts/meai-20261224/`，二进制、日志和 TRX 不入库。

| 范围 | 预期 | 实测 |
|---|---|---|
| 原版及新增回归 | 原有测试通过，数据库用例必须执行 | 原版常规 453 项通过。PostgreSQL 17.9 独立实例连续迁移两次，恢复 9/9。新增 65 项，最终全量 527/527，零跳过，见 `p0/all/` |
| C01～C06 | 请求字段按键、数组按序，数值和实际模型不丢失 | [ChatProtocolTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests/ChatProtocolTests.cs) 检查 POST、地址、认证匹配、路由头、完整 JSON、文字、终止原因、用量、释放和次数。温度 1.99999999 原样发送，响应头 req-7 优先，无头时取 resp-9 |
| C07～C08 | 200 内嵌错误和非成功状态都不伪造答案 | 200 内嵌错误不重试。缺失 choice 为 ResponseInvalid。400 格式能力、一般 400、401/403、429、5xx、内容安全按原分类区分 |
| S01～S06 | 流中已读文字不重发，只有明确完成才交付终态 | 每次读 1 字节的 UTF-8、BOM、CRLF 和无尾换行样本返回“好”一次、stop 一次、2/1/3。仅 DONE 成功，只有 length 后 EOF 成功。截断或错误帧无终块。取消及超时分开捕获，随后可复用名额 |
| R01～R05 | Azure Responses 的终态和请求字段独立校验 | [AzureResponsesChatTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs) 21/21。仅 DONE 失败。有增量不重放终态全文，缺失增量补发一次，事件多行累计超限拒绝 |
| T01～T06 | 重试、预算、名额、治理和 Agent 发送证据保持一致 | 429 后成功发 2 次，持续 503 发 3 次，取消不重试。真实字节、行限额、等待者取消、提早退出和报告器故障由协议测试及 Core.Tests 覆盖。ModelBoundaryTests 核对重定向、断连和最后一次预算，最多 1 次发送 |
| 反向验证 | 人为缺陷必须使相应用例失败 | 只在测试编译时去掉 strict 两项、额外调用一次、复制首块、删除唯一 DONE，精确触发 5 个失败，见 `p0/mutations/`。还原后重新构建并复测 |
| 七包与调用方 | API、源码、旧二进制分开验证 | Abstractions、Core、OpenAI、Azure、DeepSeek、Qwen、QuestionGeneration 分别对照，7/7 通过。依赖图一致。旧程序重新编译和原 DLL 均成功，逐个输出的版本与 MVID 一致，见 `p0/rebuilt.log`、`p0/binary.log` |

**原有行为差异**　Schema 空名或非对象由工厂先抛 `ArgumentException`，其他无效请求由路由抛 `AIConfigurationException`。两者均零发送。普通响应缺用量得到零值，流式缺用量为空，合计冲突保留原值。旧 Chat Completions 的计数超出 Int32、SSE JSON 破损均抛 `JsonException`。这些事实单独记录，避免把 SDK 默认行为当作基线。

**复现**　按[设计中的命令](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#verification)执行。P0 的控制台项目位于该阶段提交的 `MS.Microservice.AI/test/Compatibility/`，用新建空目录作为唯一运行参数。保存其 DLL 后，另行编译相同源码，再把保存的 DLL 放入候选输出目录，使用候选依赖和运行时配置运行。原 DLL 的 SHA-256 为 `AE0DD27D3BD48BE0AE1EBCE1765D126101DE0CE2C42042F40D43EFF2C3A9FEC2`，载入的 AI 程序集版本均为 1.0.0.0。包用 `dotnet pack -c Release --no-build --no-restore`，分别指定 `1.0.0-baseline` 与 `1.0.0-p0`，按仓库脚本开启 PackageValidation、RunApiCompat 及参数名规则，并将每个包的 PackageValidationBaselinePath 指向其基线包。依赖图由 `dotnet list MS.Microservice.AI/MS.Microservice.AI.slnx package --include-transitive --no-restore --format json` 导出。

**环境说明**　首次还原、构建和沙箱 VSTest 进程分别遇到 TLS、文件读取和进程提前退出问题。已在宿主还原和测试，构建使用 `-m:1 -nr:false -p:UseSharedCompilation=false -p:CleanFile=Meai.FileListAbsolute.txt`，避免先前中间文件读取失败。失败记录单独保留，不计入通过结果。
