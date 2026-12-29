# 本地化验收记录

2026-12-29，Windows，.NET SDK 11.0.101，Release。按[设计文档](../../components/localization-design.md)验证两个独立包及 Reference 接入。

| 验收项 | 结果 |
|---|---|
| 本地化 | 17/17。并发请求语言隔离、默认回退、缺失资源、错误明细和两条 500 路径通过。 |
| Reference | Domain 22/22、Application 12/12、Web 93/93。两类 409 各有对应标题，订单、资料和分页校验通过，切换语言后幂等回放字节一致。 |
| 公共组件与架构 | AspNetCore 120/120、Architecture 47/47。Docker 还原图静态检查覆盖 20 个项目，未启动容器。 |
| 资源与包 | 4 组共 19 个键的中英文占位符一致。导出 6 个项目，在仓库外用本地 NuGet 包发布消费者，运行发布目录中的 DLL，中文资源查找通过。 |

共 311 项测试通过，无失败或跳过。未执行全仓测试或远程发布。

独立对照确认，为 `Error` 添加 `Reason` 会改变相等性并新增 JSON 字段，故保留共享类型。首次消费验证在收集 SDK 版本时阻塞，提前查询后重跑成功。包输入取自 `e2ffaa2`，验证脚本见 `951e131`。

```powershell
dotnet test MS.Microservice.Localization/MS.Microservice.Localization.slnx -c Release
./build/validate-module-consumption.ps1 -Modules MS.Microservice.Localization,MS.Microservice.Localization.AspNetCore -ReportPath artifacts/validation/localization-consumption.json
```
