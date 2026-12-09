# 后台任务的强类型契约

任务的注册方和提交方约定同一个任务名、版本和载荷类型。在包含契约声明的 C# 项目中引用 `MS.Microservice.Tasks`，并添加 `MS.Microservice.Tasks.Generators` 包（`PrivateAssets="all"`）。编译器会为每个声明生成两个方法，其他项目引用契约程序集即可调用。

```csharp
using MS.Microservice.Tasks;

public sealed record ExportRequest(Guid ReportId);

[JobContract<ExportRequest>("report.export", 1)]
public static partial class ExportJob;
```

契约类应放在命名空间或全局作用域，使用 `public` 或 `internal`，并声明为非泛型的 `static partial class`。载荷类型必须能从契约的公开范围访问。

任务名长度为 1 到 128 个字符，可用 ASCII 字母、数字、点、短横线和下划线。版本从 1 开始。声明中的名称或版本超出这些范围时，编译器在特性处报告 `MSJOB002`，与注册和提交时使用的规则一致。

```csharp
// 启动时注册。ExportHandler 实现 IJobHandler<ExportRequest>。
ExportJob.Register<ExportHandler>(services, options =>
{
    options.Queue = "reports";
    options.Timeout = TimeSpan.FromMinutes(5);
});

// 接到请求时创建任务。传入其他 DTO 会在此处产生编译错误。
var submission = ExportJob.Create(jobId, scope, new ExportRequest(reportId),
    queue: "reports", maximumAttempts: 2);
await jobs.SubmitAsync(submission, cancellationToken);
```

`Register` 调用现有的 `AddJobHandler`。每个宿主自行选择处理器、执行队列、超时和重试策略。`Create` 调用 `JobSubmission.Create`，立即把载荷序列化为 JSON。提交方仍可设置队列、最大执行次数、首次可执行时间和 JSON 选项，自定义队列和 JSON 设置应与执行方一致。

生成的 `Name` 和 `Version` 常量可用于查询现有任务。迁移已有任务时应沿用原有名称、版本和载荷字段，以便工作进程继续读取队列中的旧任务。数据库和调度器沿用宿主现有配置。
