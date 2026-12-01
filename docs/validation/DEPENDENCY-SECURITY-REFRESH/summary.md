# 依赖安全告警的清单刷新

2026 年 12 月 1 日，以 `bc31dbd` 为基线。安全页的 91 个未处理项全部来自 Dependabot，落在 4 份清单的 4 个包上；代码扫描没有分析结果，密钥扫描在该仓库未启用，因此没有其他来源的告警需要处理。

| 清单 | 包 | 告警 | 修复前 | 修复后 |
| --- | --- | ---: | --- | --- |
| `worker/ocr-requirements.txt` | Pillow | 43 | 12.3.0 | 13.0.0 |
| `worker/video-requirements.txt` | Pillow | 43 | 12.3.0 | 13.0.0 |
| `build/docs_site/requirements.txt` | pymdown-extensions | 3 | 10.21 | 11.0.1 |
| `build/docs_site/requirements.txt` | mkdocs-material | 1 | 9.7.5 | 9.7.7 |
| `scripts/package.json`、`scripts/bun.lock` | defuddle | 1 | 0.10.0 | 0.19.13 |

严重度为 critical 10、high 50、medium 31。Pillow 的 43 条在两个 worker 清单上各计一次，同一轮版本升级同时关闭两边；`defuddle` 的修复版本是 0.19.1，锁文件取当前 `^0.19.1` 范围内最新的 0.19.13。

## 验证

- 文档站按改动后的 `requirements.txt` 建立独立环境并安装 mkdocs 1.6.1、mkdocs-material 9.7.7、pymdown-extensions 11.0.1、beautifulsoup4 4.13.5。`python -m mkdocs build --strict` 用时 43 秒成功；`python build/docs_site/check_site.py artifacts/docs-site` 输出 `391 Git documents, 394 HTML files, 0 redirects, 391 documents indexed, 0 errors`。新增的 `pymdownx.superfences`、`pymdownx.slugs.uslugify` 与 `material` 主题在 11.0.1 / 9.7.7 下照常工作。
- OCR worker 端到端运行识别出 `Hello OCR 2026`（0.994）和 `中文识别测试`（0.998），覆盖 Pillow 13 的 `Image.open`、`convert("RGBA")` 与 `Image.alpha_composite` 路径。
- `Ocr/ocr_contracts.py` 通过 8 项（跳过 1 项需真实模型的用例），`Tables/table_contracts.py` 通过 11 项，`VideoWatermarkRemoval/flow_contracts.py` 通过 8 个流用例和 5 个有理坐标用例，`video_fixtures.py` 生成 10 个夹具，`detector_contracts.py` 通过字节替换、等长 SHA 不符、截断和一次真实模型加载。
- `dotnet test MS.Microservice.Media/test/MS.Microservice.Media.Inference.Tests -c Release --no-build` 通过 **233 项**，失败 0 项，跳过 0 项，用时 11 分 43 秒。0 跳过说明配了模型变量的 OCR、水印检测、MI-GAN、BiRefNet 和 Swin2SR 用例都实际执行了，Python worker 通过 C# 调用链读到的就是 Pillow 13。
- 用仓库自己的 `html-to-markdown.ts` 调用 `extractContent`，返回值 `conversionMethod` 为 `defuddle` 且无回退原因，标题、作者、发布时间、封面与正文链接均正确解析，页脚被剔除。

## 未能在本机执行的部分

- `dotnet build` 与 `dotnet test` 默认起不来：MSBuild 需要访问 `\\.\pipe\LOCAL\dotnet_*`，会话沙箱拒绝命名管道。另外测试进程无法在 `%TEMP%` 下建立临时目录，把 `TEMP` 指到工作区目录后测试才可运行。上述 233 项是在 `TEMP` 重定向、复用既有 Release 二进制（本轮没有 C# 代码改动）的条件下取得的。
- `bun install` 未能运行：本机安全代理对未签名进程返回加密后的文件内容，bun 读到的 `package.json` 以 `%TSD-Header-###%` 开头，无法解析。`bun.lock` 因此按同一份 `package.json` 在 npm 中解析出的依赖树改写，改动只有 `defuddle`、`temml`、`mathml-to-latex`、`@xmldom/xmldom` 四条；核对脚本确认根依赖范围全部被满足、每条都带 sha512，且修改前后的自检差异完全一致。建议在能运行 bun 的环境执行一次 `bun install`，确认锁文件无需重写。
- 推送后 Dependabot 会在默认分支下次扫描时重新评估清单；只有清单进入默认分支，安全页的计数才会下降。

## 相关文档

`MS.Microservice.Media/src/MS.Microservice.Media.Inference/README.md` 与 `MS.Microservice.Media/docs/video-watermark-removal.md` 里“已验证环境为 Pillow 12.3.0”的表述已同步为 13.0.0；夹具 README 记录的是生成时的 Pillow 版本，属于历史事实，未改动。
