# 任务处理器超时取消回调验收

2026-11-30，基线 `ae2b308`，Windows，.NET SDK 11.0.100。变更范围为 Tasks 执行器、其模块测试及执行设计说明。

## 修复前

执行器通过 SQLite 领取一个任务。处理器向业务令牌注册抛出 `InvalidOperationException` 的取消回调，并保持执行直到测试放行。测试时钟保留 .NET 为该处理器的超时令牌注册的实际定时器回调；处理器开始后，测试在线程内调用它并观察异常。

```powershell
dotnet test MS.Microservice.Tasks/test/MS.Microservice.Tasks.Tests -c Release --no-restore --filter FullyQualifiedName~TimeoutContainsThrowingCancellationCallbacks
```

聚焦测试失败 1 项。`Record.Exception(fire)` 收到两层 `AggregateException`，内部错误为 `Controlled cancellation callback failure.`，栈经过 `CancellationTokenSource.ExecuteCallbackHandlers` 返回到时钟回调。此结果证明异常逃出定时器回调；测试保持在受控线程内，未验证真实宿主进程终止。

## 修复后

```powershell
dotnet restore MS.Microservice.Tasks/MS.Microservice.Tasks.slnx --configfile nuget.config
dotnet test MS.Microservice.Tasks/MS.Microservice.Tasks.slnx -c Release --no-restore
```

解决方案还原成功。Release 测试合计通过 38 项，失败 0，跳过 0。

| 测试程序集 | 通过 |
| --- | ---: |
| MS.Microservice.Tasks.Tests | 31 |
| MS.Microservice.Tasks.Messaging.Tests | 3 |
| MS.Microservice.Tasks.Dashboard.Tests | 4 |

回归用例确认抛错回调确已收到取消信号，定时器调用正常返回。容量为 1 时，第一个处理器的异步资源清理结束前，第二个任务仍为 `Queued`。清理结束后，数据库只保留一次失败尝试，错误码为 `execution_timeout`；第二个任务随后完成。

已有测试继续覆盖持久取消优先于结束写入、停机期限、恢复重排及落库失败后的收敛。本次未修改数据库模型或执行槽释放规则。[关键代码前后对照](../../../MS.Microservice.Tasks/docs/execution-design.md#超时通知遇到抛异常的取消回调)
