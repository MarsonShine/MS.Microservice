# GitHub Packages 自动发包验收

2026-12-04，Windows，基线 `882c1ef`，.NET SDK `11.0.100`。

- `./build/pack-release-modules.ps1 -GitHubPackages -OutputDirectory <新目录>` 生成 18 个 `0.1.0` 包。包内的仓库地址、许可证和 SHA-256 检查通过。19 条内部依赖指向本轮版本，依赖排在使用者之前。
- 使用共享配置打包临时组件，`.csproj` 中的 `PackageId`、`PackageVersion`、作者和说明保留，仓库地址取共享配置。
- 原有 NuGet.org 打包入口使用 `nuget-v0.2.0-rc.1` 生成 18 个标签版本包。
- 将工作流的发布步骤指向本机模拟 NuGet 源。服务索引验证认证，上传先返回 409，再返回 201。工作流继续上传并清理临时配置。
- 工作流 YAML 的触发分支、包配置路径、排队和任务权限通过结构检查。

提交 `412fe4f` 推送到 `master` 后，GitHub 托管运行的 `pack` 和 `publish` 均成功，首批发布 18 个 `0.1.0` 包。[首次远端运行记录](https://github.com/MarsonShine/MS.Microservice/actions/runs/47316985748)

发包入门指南更新后，`python -m mkdocs build --strict --site-dir artifacts/package-guide-site` 和 `python build/docs_site/check_site.py artifacts/package-guide-site` 均通过。站点索引 408 篇文档，生成 411 个 HTML 文件，检查 0 错误。
