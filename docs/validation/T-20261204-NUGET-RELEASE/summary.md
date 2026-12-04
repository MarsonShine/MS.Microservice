# NuGet 自动发布验收

2026-12-04，基线 `1e06fb0`，Windows，PowerShell 7，.NET SDK `11.0.100`。

AI 和 AspNetCore 共享 Threading。一次 Release 给四个模块及其共享依赖使用同一个版本。发布任务读取打包任务保存的清单，按依赖顺序上传同一批包。[发布工作流](../../../.github/workflows/nuget-release.yml) · [接入步骤](../../components/consumption.md#从-github-release-发布到-nugetorg)

| 验收 | 实际结果 |
| --- | --- |
| `go run github.com/rhysd/actionlint/cmd/actionlint@v1.7.7 .github/workflows/nuget-release.yml` | 退出码 0。 |
| `./build/pack-release-modules.ps1 -Tag nuget-v1.0.0 -Prerelease $false -OutputDirectory artifacts/nuget-release-local-stable` | 打包 18 个组件。全部包的 ID、版本、Apache-2.0 许可证和 SHA-256 与预期一致。19 条项目依赖使用本次版本，清单中的依赖都排在其使用者之前。 |
| `./build/pack-release-modules.ps1 -Tag nuget-v1.0.0-rc.1 -Prerelease $true -OutputDirectory artifacts/nuget-release-local-rc` | 打包 18 个组件，通过相同的包内容与依赖检查。另有 7 组无效标签或预发布标记不匹配的输入在打包前被拒绝。 |
| `./build/validate-module-consumption.ps1 -Modules $modules -ReportPath artifacts/validation/nuget-release-module-consumption.json` | `$modules` 取自发布脚本的 15 个组件。导出并构建 18 个项目，0 警告、0 错误。独立宿主从本地 NuGet 源还原并加载 15 个模块，Threading 和 Caching 的 4 项运行时检查通过。 |
| 使用发布步骤的上传循环，分别指向本地目录和模拟 HTTP 源 | 本地目录收到 18 个包。模拟 HTTP 源先返回 409，再返回 201，上传循环跳过已有版本并继续上传，退出码 0。 |
| `python -m mkdocs build --strict --site-dir artifacts/nuget-release-qa/docs-site`，随后运行 `python build/docs_site/check_site.py artifacts/nuget-release-qa/docs-site` | 通过。使用临时 Git 索引让站点构建收录新增的验收记录，最终索引 407 篇文档，生成 410 个 HTML 文件，站内检查 0 错误。 |

打包时使用与 Actions 一致的 `ContinuousIntegrationBuild=true` 和 `PackageLicenseExpression=Apache-2.0`。独立消费验收的临时目录位于工作树外，避免继承根目录的中央包管理配置。

GitHub 托管运行、Trusted Publishing 令牌交换和 NuGet.org 实际上传尚待首次发布验证。
