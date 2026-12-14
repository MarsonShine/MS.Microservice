# URL 段版本控制验收

2026-12-11 在 Windows、.NET SDK 11.0.101、net11.0 Release 上验收。独立工作树以 `51392897` 为起点，测试包含本次新增和修改的源码。[路由与版本发现说明](../../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/api-versioning.md)

| 项目 | 实测结果 |
| --- | --- |
| AspNetCore | 120 通过 |
| Swagger | 17 通过。测试宿主声明 v1、v2，自定义前缀下的 UI 同时公布两个可请求的 JSON，文档只包含自己的版本路由及公共路径，保留 Bearer 定义。 |
| Reference.Web | 81 通过。五组业务路径保留授权、限流与超时元数据。已认证请求访问无版本和 v2 路径返回 404，创建及幂等重放保留原 Location。 |
| Lab | 448 通过，15 个既有外部工具用例跳过。两种配置覆盖四个控制器的公开文档、v1 用户端点、无版本工具及消息端点的访问控制。 |

全解执行 `dotnet restore MS.Microservice.slnx --configfile nuget.config` 成功。独立工作树的全解构建在复制原生资产时耗尽系统盘空间并中止。四个项目随后使用 `dotnet test <项目> -c Release --artifacts-path <E盘输出目录>` 构建运行。Swagger、Lab 的测试进程使用该输出目录中可写的 `TEMP` 和 `TMP`。集成工作树负责全解构建与最终站点检查。模块 README 和设计说明中的 19 个相对文件链接均可解析。

## API 与依赖

`build/validate-api-compatibility.ps1 -Modules MS.Microservice.AspNetCore` 退出 1。固定基线 `883b907c` 需要本机缺少的 SDK 10.0.401，脚本在还原基线包时停止。另行从改动前的 `51392897` 归档构建 AspNetCore net11.0 基线包，使用 SDK 的 `EnablePackageValidation`、`PackageValidationBaselinePath`、`ApiCompatEnableRuleCannotChangeParameterName` 比较当前包，退出 0。该结果覆盖同框架升级。[固定基线说明](../../components/api-compatibility.md)

`dotnet package list --project MS.Microservice.slnx --vulnerable --include-transitive --no-restore` 完成。版本控制依赖未列出漏洞。解内 `MS.Microservice.StringSyntax.Analyzers` 的传递依赖 `System.Text.Json 7.0.3` 命中一个 High 公告。[GHSA-hh2w-p6rv-4g7w](https://github.com/advisories/GHSA-hh2w-p6rv-4g7w)
