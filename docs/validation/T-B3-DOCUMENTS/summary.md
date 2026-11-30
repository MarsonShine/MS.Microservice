# DOCX 兼容表示文本提取验收

基线 `a4f8c8a`，Windows、.NET SDK 11.0.100、Release。验收对象为 `WordTextExtractor.ExtractAsync` 读取正文、引用到的页眉以及 XML 预算的行为。[分支规则与源代码对照](../../../MS.Microservice.Documents/src/MS.Microservice.Documents/docs/word-template-design.md#同一段文字的多个兼容版本)

| 检查 | 结果 |
| --- | --- |
| 基线源码配最终新增用例 | 4 失败。两种 Word 命名空间均把 `Not supported` 加进正文；双页眉文档含 `Hidden` 和备用页眉文本；受限返回文本把被舍弃的 2048 个字符纳入预算而抛错。 |
| 修复后定向回归 | 4 通过。嵌套分支输出 `Price\n100\nEnd`；Open XML SDK 打包的双页眉文档输出 `Body\nHeader`；2048 个未选字符不占文本预算，仍会触发单部件 XML 字符上限。 |
| 完整 Documents 解决方案 | Documents 130 通过；Rendering 99 通过、6 跳过。合计 229 通过、0 失败、6 跳过。 |

```powershell
dotnet test MS.Microservice.Documents/test/MS.Microservice.Documents.Tests/MS.Microservice.Documents.Tests.csproj -c Release --filter FullyQualifiedName~Extract_AlternateContent
dotnet test MS.Microservice.Documents/MS.Microservice.Documents.slnx -c Release
```

基线红测使用独立临时导出的 `a4f8c8a` 源码，仅复制最终测试文件。最终夹具构建后也以 `--no-build` 复跑完整解决方案。六个跳过项需要本机 LibreOffice；这些用例未运行。提取用例直接调用流式公共入口，覆盖 Strict／Transitional 正文、前缀重新绑定、多个候选、空分支、缺少 Fallback 以及选中页眉自身的兼容表示。模块 Markdown 预览已检查图示文字、选择方向及相对链接。
