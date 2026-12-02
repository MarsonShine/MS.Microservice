# 在 Lab 里把一份 CSV 跑成后台任务

Lab 的同步导入已经能告诉你哪一格有问题。把下面这份商品表交给 `csv/import`，会得到 422。第 3 条逻辑记录的“数量”列填了负数，两个有效商品也只参加校验。后台入口用同一份文件做另一件事。它先返回任务地址，用户离开页面以后，Coravel 还会接着处理。 [同步导入端点](../../samples/Lab/MS.Microservice.Lab/Controller/SpreadsheetToolsController.cs) · [后台 CSV 端点](../../samples/Lab/MS.Microservice.Lab/Controller/CsvTaskController.cs)

```csv
编号,名称,数量,单价
101,铅笔,2,1.50
102,练习本,-1,3.00
103,橡皮,4,2.00
```

## 打开实验库，提交一份文件

库放在 Lab 内容目录下的 `.tools/data-transfer/data-transfer.db`。从仓库根目录运行下面的命令，或者把绝对路径改成 `ToolDemos:DataTransferDirectory` 指向的目录下同名文件。Lab 运行时用读写模式打开已有库，缺库时入口返回 503。已有任务继续存在独立的 `tasks.db` 里。 [数据库和初始表](../../samples/Lab/MS.Microservice.Lab.Persistence/Tools/LabCsvDatabase.cs) · [宿主注册](../../samples/Lab/MS.Microservice.Lab/Application/Tools/TaskCenterDemo.cs)

```powershell
$db = Join-Path $PWD 'samples/Lab/MS.Microservice.Lab/.tools/data-transfer/data-transfer.db'
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -c Release -- --context data-transfer --database $db
```

1. 登录 Lab，向 `POST /api/lab/tools/files` 上传 `products.csv`。把返回的 `key` 填到 `POST /api/lab/tools/tasks/csv/import` 的 `fileKey`。
2. 从 `202` 的 `Location` 或任务面板查看进度。调用方可以提供 `jobId`，网络重试时用同一个 ID 和文件引用，Tasks 会返回已有任务。换了文件再用同一个 ID 会得到 409。
3. 用 `GET /api/lab/tools/tasks/csv/{jobId}/import-summary` 看统计。示例完成后是写入 2 条、拒绝 1 条。下载成功任务的 `resultReference`，报告里能看到 `3,3,quantity`。
4. 把成功导入的 `jobId` 填进 `POST /api/lab/tools/tasks/csv/export` 的 `importJobId`。等新任务成功，按 `resultReference` 下载文件，核对商品 101 和 103。

上传的键指向不可覆盖的文件。任务打开前如果有人通过文件入口删除了它，任务会失败。下载和导出都从登录身份取 Scope，所以拿到他人的任务 ID 也只能得到 404。 [输入文件契约](../../src/MS.Microservice.Core/IO/IFileStorage.cs) · [提交与下载代码](../../samples/Lab/MS.Microservice.Lab/Controller/CsvTaskController.cs)

## 坏行和中途取消怎么处理

处理器用 `CsvHelper.ReadAsync` 一条条读逻辑记录，每 128 条结成一批。一次 `SaveChangesAsync` 提交这一批的有效商品和累计计数，写完就丢掉 EF 的跟踪对象。商品按 Scope、导入任务和原始行号存；同一个商品编号出现两次时，导出的两条记录仍按原顺序排列。拒绝行只往报告写行号、列号和错误码。读完整份文件并发布报告后，任务可以成功并同时带着拒绝计数。 [导入批次和校验](../../samples/Lab/MS.Microservice.Lab/Application/Tools/CsvTransferJobs.cs)

可以把样例扩大到 129 行，在第一批提交后再取消。前 128 行和计数还在，最后一行没有写入，任务也没有可下载的结果。无法继续解析或数据库中断时同样保留了之前的提交。因为这个 Lab 处理器没有提供重复执行一整份文件的语义，导入只允许一次执行，自动恢复也不重跑；修好文件后另开任务。 [任务重试条件](../src/MS.Microservice.Tasks.EFCore/EfCoreJobStore.cs#L274) · [取消测试](../../test/MS.Microservice.Lab.Tests/Tools/CsvTaskApiTests.cs)

这个入口接受最多 20 MiB、20,000 条记录。商品名最多 128 字符，解析器还限制字段数和记录长度。导出从已成功的那批商品开始，按行号读下一页。写入器 `WriteRowsAsync` 直接等下一条异步记录，和同步入口共用转义、编码及写缓冲。文件落在临时磁盘上，内存主要跟批大小和记录长度走。 [CSV 写入器](../../src/MS.Microservice.Excel/CsvHelper.cs) · [导出分页](../../samples/Lab/MS.Microservice.Lab/Application/Tools/CsvTransferJobs.cs)

## 文件写好以后，什么时候能下载

处理器先登记尝试的文件键，再写私有临时文件。文件写完整才交给 `LocalFileStorage` 保存，最后把下载地址返回给 `JobExecutor`。假如这时任务库暂时不可用，文件已经在磁盘上，下载端点仍会等成功终态。执行器在线时会重试写入终态。如果进程先退出，清理器按持久状态检查尝试，保留还在执行或收尾的文件，回收失败和取消留下的产物。成功产物在完成后保留七天。 [结果写入与回收](../../samples/Lab/MS.Microservice.Lab/Application/Tools/CsvTransferFiles.cs) · [执行器收尾](execution-design.md)

```mermaid
---
config:
    sequence:
        actorMargin: 24
        width: 108
        mirrorActors: false
---
sequenceDiagram
    accTitle: CSV 任务收尾与私有结果下载时序
    participant H as 下载端点
    participant S as IJobStore
    participant E as JobExecutor
    participant F as 私有存储
    E->>F: 处理器写完整文件
    E->>S: CompleteAsync 提交引用
    H->>S: 按 Scope 查询任务
    alt 已成功且有引用
        H->>F: 打开结果文件
        F-->>H: 返回文件流
    else 未成功或不可见
        H->>H: 返回 404
    end
```

Lab 测试在第一批真实提交后发送取消，也在结果已写完、任务尚未完成时尝试下载。测试另外核对同 ID 重试、其他账号访问、错误报告、导出，以及取消后的文件回收。下面的命令在仓库根目录执行。 [Lab CSV 测试](../../test/MS.Microservice.Lab.Tests/Tools/CsvTaskApiTests.cs)

```powershell
dotnet test MS.Microservice.Tasks/MS.Microservice.Tasks.slnx -c Release
dotnet test test/MS.Microservice.Excel.Tests -c Release
dotnet test test/MS.Microservice.Lab.Tests -c Release --filter 'FullyQualifiedName~CsvTaskApiTests|FullyQualifiedName~SpreadsheetToolsApiTests|FullyQualifiedName~TaskSearchToolsApiTests'
```
