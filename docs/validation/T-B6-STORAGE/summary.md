# S3 预签名端点与 HEAD 元数据验收

基线 `b23605a39dca856e0d515562dabd98bbaf8c7591`，Windows，.NET SDK 11.0.100，AWSSDK.S3 4.0.104.2。使用真实 `AmazonS3Client`、测试凭据和回环 HTTP 端点调用公开存储接口。[实现与调用时序](../../../src/MS.Microservice.Storage.S3/docs/s3-file-storage-design.md#直接读取和持链接读取如何到达同一端点)

| 验收 | 基线结果 | 修复后 |
| --- | --- | --- |
| 自定义 HTTP `/gateway` 端点、非默认端口、`UseHttp = false` | 直接 GET 成功，预签名 URL 却使用 HTTPS | SDK 直接 GET 和按签名 URL 发起的 HTTP GET 均取回 `04 05 06`。回环端对两种请求分别验签。 |
| 包含 Last-Modified 的成功 HEAD 省略 Content-Length | 非空对象的大小报为 0 | 抛出 `InvalidDataException`；显式声明 3 和 0 时分别正确返回 3 和 0 字节。 |
| 默认区域端点、显式 HTTPS 端点 | — | 两种情况下均签发 HTTPS；安全端点自带的端口、路径前缀也有断言。 |

```powershell
dotnet test test/MS.Microservice.Storage.S3.Tests/MS.Microservice.Storage.S3.Tests.csproj -c Release --filter "FullyQualifiedName~MetadataRejectsAnUnknownSize|FullyQualifiedName~PresignedReadUsesTheSameCustomEndpoint"
dotnet test test/MS.Microservice.Storage.S3.Tests/MS.Microservice.Storage.S3.Tests.csproj -c Release
```

增加回归但保留基线实现时，两个公开入口用例均失败。修复后连同两个 HTTPS 对照，定向 4 项通过。完整 S3 Release 测试 29 通过、0 失败、0 跳过。既有回归覆盖条件创建、HTTP 403 与缺失对象区分、输入流所有权及下载响应释放。

另以独立回环服务核对 SDK 单次重试。输入 `09 04 05 06` 从位置 1 开始，首次 PUT 收到 503 SlowDown，客户端允许一次重试。服务器两次都收到 `04 05 06`，调用结束时原始输入仍打开。

Markdown 预览采用站点相同的 superfences 配置与 Mermaid 脚本，Edge 已生成时序 SVG 并核对八个消息标签和调用方向。以上未连接真实 AWS 或 MinIO，也未进行云端 TLS 或 IAM 验收。
