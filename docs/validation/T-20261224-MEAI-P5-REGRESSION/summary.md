# P5 第 4 项全仓回归

2026-12-24，基于 `9c09c1e`。**PARTIAL，暂缓回退演练和发布。** 全仓默认测试通过。原生补测、容器与依赖审计另列，不能用默认测试的退出码代替。

## 视频快照与分析器依赖修复

**本批通过，P5 第 4 项仍有受阻检查。** 原 160 项跳过中累计 146 项通过，13 项消息集成与 1 项 Redis 实库测试受阻。容器构建和健康检查也未执行。下方全仓数字及覆盖率来自修复前的完整运行，修复后复验了受影响的项目和全仓依赖。逐项表保留历史结果，最后一列列出本批四项复验。

### 视频去水印

同一输出父目录内连续处理视频时，原实现先移出子目录再递归删除快照目录。Windows 本机空白文件探针复现了这个顺序触发的拒绝访问（8 次中 4 次）。单独移动、单独删除以及使用同级暂存目录各 10 次均未复现。改文件名或同步写入仍能复现。实验确定了触发条件，未确定底层文件系统原因。

现在将快照和待发布结果放在同级的独立目录。处理和校验成功后先清理快照，再检查取消并原子移动结果。失败时清理两个目录，保留原始异常及清理错误。新增空视频用例检查失败后无残留、源文件仍在。

使用同一套 Python、FFmpeg、MI-GAN 与水印检测模型。四项在修复前全部失败，修复后完整视频组 46/46 通过，另换临时目录复验 4/4。原始报告位于 `fix/before.trx`、`fix/all-video.trx` 和 `fix/repeat.trx`。

### 依赖审计

在 [中央版本文件](../../../Directory.Packages.props) 中只为分析器固定传递依赖 `System.Text.Json 11.0.1`，保持 Roslyn 4.8.0。还原后用 `dotnet nuget why` 确认实际版本。分析器 Release 构建无警告、无错误，测试 5/5，本地包只含分析器 DLL 和元数据、说明文件。未发布。

首次审计遇到网络 EOF，原参数重试后 138 个项目均无漏洞命中（`fix/audit2.json`）。另从各项目还原清单提取 337 个不同的包及版本组合，对照 [NuGet 漏洞数据](https://api.nuget.org/v3/vulnerabilities/index.json) 的基础页与增量页，没有命中。用旧版 7.0.3 做对照仍可检出原公告。

## 全仓与历史用例

在 Windows x64 上按 [CI](../../../.github/workflows/dotnet-ci.yml) 还原、构建 Release，并用临时 PostgreSQL 运行全仓测试。SDK 11.0.101。原工作区首轮为 4,100 通过、613 失败、160 跳过，其中 553 项直接报临时目录访问被拒。独立副本使用同一提交、本地可写的临时目录和独立数据库，重新还原和构建，0 警告、0 错误。未放宽超时、修改断言、刷新基线或关闭诊断。

```powershell
dotnet restore --configfile nuget.config
dotnet build -c Release --no-restore -m:6
./build/test-agent-harness-postgres.ps1
dotnet test -c Release --no-build -m:3 -nr:false --verbosity normal --collect "XPlat Code Coverage" --settings coverlet.runsettings --logger trx --results-directory artifacts/test-results
```

恢复脚本和全仓测试都要将 `AGENT_HARNESS_TEST_POSTGRES` 指向专用测试库。全仓 55 份 TRX 共 4,713 通过、0 失败、160 跳过，含 AI 943 项。55 份 Cobertura 按 CI 排除生成文件后，行覆盖率 86.2%（14,633/16,956），分支覆盖率 82.2%（8,583/10,434）。此轮在 Excel 性能夹具修复前执行，之后单独重编并复验受影响项目。

Azure Chat 阶段为 4,406 通过、13 失败、160 跳过。按完整用例名和参数核对，10 项 HTML 渲染和 3 项 SMTP 证书测试全部通过。原盘与独立副本表现不同，证据不足以确定具体的系统策略。未修改渲染、证书或 AI 代码。

[逐项对照](cases.tsv)保留历史失败与跳过各自的结果。参数化测试在启用后可能展开多行，只有所有变体都通过才计为一项通过。补测的通过数不累加到全仓结果。

| 历史跳过组 | 原条目 | 补测结果与条件 |
|---|---:|---|
| FFmpeg | 42 | `RUN_MEDIA_FFMPEG_TESTS=true`，Media 256/256 |
| 推理 | 64 | 修复前同盘复验 230/233，单独换目录后视频去水印类 15/19。修复后 4 项均通过。 |
| Excel | 19 | `MS_MICROSERVICE_RUN_PERF_TESTS=1`，191/191，含全部性能基线 |
| Lab | 15 | `RUN_LAB_TOOL_NATIVE_TESTS=true`，478/478。自动去水印与视频修复初次返回 422，同盘 Python 环境复验通过 |
| LibreOffice | 6 | `LIBREOFFICE_TEST_PATH` 指向本地 26.8.1 的 soffice.com。初次 7 个参数变体失败，出现退出码 -1073740791。改用较短的临时路径和 CPU 渲染（`SAL_DISABLESKIA=1`、`SAL_DISABLE_OPENCL=1`）后 107/107。默认硬件路径仍有风险 |
| 消息恢复 | 13 | BLOCKED。依赖 Testcontainers 创建 PostgreSQL 和 RabbitMQ，未启用 `RUN_MESSAGING_INTEGRATION_TESTS` |
| Redis | 1 | BLOCKED。未配置 `MS_CACHE_REDIS_TEST_CONNECTION`，本机无可用的独立 Redis 实例 |

推理与 Lab 使用本地 FFmpeg、PP-OCRv5、MI-GAN、BiRefNet、Swin2SR 和水印检测模型。配置 `MS_MEDIA_OCR_PYTHON`、`MS_MEDIA_OCR_MODELS`、`MS_MEDIA_WATERMARK_PYTHON`、`MS_MEDIA_WATERMARK_MODEL`、`MS_MEDIA_MIGAN_MODEL`、`MS_MEDIA_BIREFNET_MODEL`、`MS_MEDIA_SWIN2SR_MODEL`。首次独立补测有 20 项推理失败，日志中可见 Python 写入遮罩图被拒、临时目录不可用。保留原日志，在测试目录所在盘复制原虚拟环境后复测。

### 修复前的 160 项补测记录

**142 项补测通过，3 项重复失败，1 项结果不稳定，14 项受阻。** 逐项表的“补测”取各项目配置齐备后的完整运行，“视频类复验”另记换目录后该类的结果，横线表示不涉及。首次完整补测通过的 143 项中，有 1 项在视频类复验时失败，最终从通过数中扣除。

推理完整运行的 `FineVfr`、`QuarterTurn`、`QueuedRequest` 在 C 盘临时目录失败。改到工作区的新目录后，这三项仍失败，`AacNonzeroOrigin` 也失败。[视频处理器](../../../MS.Microservice.Media/src/MS.Microservice.Media.Inference/VideoWatermarkRemoval/VideoWatermarkRemover.cs)创建快照或[清理工作目录](../../../MS.Microservice.Media/src/MS.Microservice.Media.Inference/WatermarkRemoval/RemovalWorkspace.cs)时报 `UnauthorizedAccessException`，涉及 `original.bin`。原始结果见 `redo/infer.trx` 和 `video/video.trx`。现有证据无法区分系统访问策略与文件生命周期问题，未修改文件权限、吞掉异常或添加重试。后续的隔离实验与修复结果见上文。

## Excel 性能测试（上轮工作区记录）

以下结果依赖上轮工作区的 Excel 测试改动，该改动未纳入本批视频与依赖修复提交。

[导入基线](../../../test/MS.Microservice.Excel.Tests/Excel/PerformanceBaselineTests.cs)原先在读取前等待整个工作簿写完。用原生成器复现，1 万行约 256 KB，5 万行约 1.29 MB，均超过默认暂停写入阈值 65,536 字节。两次写入都要等待读取，测试无法启动读取。现从已有字节创建 `PipeReader`，在计时前准备数据，在 `finally` 中完成读取器。保留导入 API、预热、测量次数和行数断言。启用性能基线后 191/191 通过。默认覆盖率模式重跑为 172 通过、19 跳过，与全仓中该项目的测试名、参数、结果逐项一致。此次只检查用例能否完成，不据此比较性能。

## 其他门禁

| 检查 | 结果 |
|---|---|
| 构建与公共契约 | 布局、22 包 API 兼容性及检测器自测、平台消费、Core 与 Reactive 独立消费通过。值对象打包消费按预期检出 16 条负例诊断，独立脚本退出 0 |
| 编译与工具 | EventBus 和 Threading 基准项目、EF 编译模型检查通过。原目录工具还原受限，在独立副本还原工具。EF 复验开启 NuGet 审核，未忽略失败源 |
| PostgreSQL | 临时本机 16.16 和 17.12 各执行两次迁移，各通过 9/9 恢复用例。仅监听回环地址，均已停止。全仓使用 17.12，未运行 CI 的容器镜像 |
| Web 与容器 | 本地 Web 输出通过。按 [Dockerfile](../../../Dockerfile) 的 COPY 顺序单独验证项目还原、`UseAppHost=false` 构建和入口 DLL。按用户要求不启动 Docker，镜像构建、非 root 启动和容器内 `/health/live` 未验证 |
| 依赖审计 | `dotnet list package --vulnerable --include-transitive --no-restore --config nuget.config --format json` 检查 138 个项目。七个 AI 包无命中。构建分析器 `MS.Microservice.StringSyntax.Analyzers` 经 `Microsoft.CodeAnalysis.Features 4.8.0` 引入 `System.Text.Json 7.0.3`，修复前命中高危 [GHSA-hh2w-p6rv-4g7w](https://github.com/advisories/GHSA-hh2w-p6rv-4g7w)。命令退出 0 不代表无漏洞 |

本地原始日志位于 `artifacts/meai-20261224/p5-regression`。全仓首轮与独立复验目录分别由 `root-dir.txt` 和 `serial-dir.txt` 标识。保留失败记录，未对外上传产物。
