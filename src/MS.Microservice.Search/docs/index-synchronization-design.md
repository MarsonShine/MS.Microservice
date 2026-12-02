# Search 怎样从文件恢复索引

在 Lab 上传 `report.txt` 和 `appendix.txt`，等后台任务建完索引，再搜它们的正文。调用 `DELETE /api/lab/tools/search/appendix?version=2` 撤下附录，原件还能下载。再通过 `DELETE /api/lab/tools/files/{key}` 撤回报告，原件也会从文件入口消失。索引目录丢失以后，这两种删除都要算数，仅扫磁盘会把仍在的附录重新加回来。 [文件端点](../../../samples/Lab/MS.Microservice.Lab/Controller/FileToolsController.cs) · [索引端点](../../../samples/Lab/MS.Microservice.Lab/Controller/SearchToolsController.cs)

## 让这次实验使用文档登记

先停止 Lab。从仓库根目录初始化 SQLite 库，再按平常的方式启动 Lab。登记默认在 Lab 内容根的 `.tools/search-catalog/documents.db`，每一代索引都放在 `.tools/document-search` 下面。若配置过 `ToolDemos:SearchCatalogDirectory` 或 `ToolDemos:SearchIndexDirectory`，命令也要用实际的绝对路径。 [Lab 启动方式](../../../docs/labs/README.md)

```powershell
$lab = Join-Path $PWD 'samples/Lab/MS.Microservice.Lab'
$db = Join-Path $lab '.tools/search-catalog/documents.db'
$index = Join-Path $lab '.tools/document-search'
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -c Release -- --context search --database $db
$env:ToolDemos__SearchCatalogEnabled = 'true'
```

打开 `SearchCatalogEnabled` 后，Lab 把 `/api/lab/tools/tasks/documents/index` 提交的文档写进登记。启用时需要保留这份库，找不到就停止启动。已有的直接索引模式仍是默认值。切换到登记后，用原账号重新提交想保留的文件键和文档 ID，Scope 由登录身份决定。旧索引只存了正文摘录，无法补回完整登记。 [宿主接线](../../../samples/Lab/MS.Microservice.Lab/Application/Tools/TaskCenterDemo.cs) · [提取正文的处理器](../../../samples/Lab/MS.Microservice.Lab/Application/Tools/DocumentIndexJobHandler.cs)

## 一次撤回怎样走到索引

以 `report.txt` 为例，第一次提交是版本 1，替换正文是版本 2，撤回原件时登记版本 3 的删除记录，也就是墓碑。旧的版本 2 晚到时，不能盖过墓碑。文件删除先在同一个 SQLite 事务里写入撤回标记及相关文档的墓碑，再删磁盘文件。磁盘删除失败时，读文件的入口也会先看到标记并返回 404，重试删除可以补做磁盘操作。在途提取即使读到了原件，写入登记前也要在事务里重新检查这个标记。

每个版本留下当时提取出的文字和元数据，重跑作业时用已登记的版本继续同步。这样 OCR 结果只需接受一次。相同版本换了文件键、文件名、逻辑路径或 OCR 选项会冲突。带文件引用的版本最多取 `long.MaxValue - 1`，留出一个更高版本供物理撤回。SQLite 事务分配递增序号，后一个写事务不能先拿到序号再越过前一个提交。登记和索引都在私有目录，登记会保留历史版本的正文，用来重放和回切。 [登记事务](../../../samples/Lab/MS.Microservice.Lab.Persistence/Tools/LabSearchCatalog.cs) · [Search 的版本规则](../README.md#更新删除和发布)

## 发布以后再记住读到哪里

文档任务提交登记后，会等索引同步到这条变更的序号。这一步失败，任务仍可能失败，已提交的登记会留给每两秒一轮的后台扫描继续处理。后台扫描刷新索引时，任务历史仍保留原来的执行结果。两条入口共用一个写入锁，按序号每页取最多八条。即使每篇都有 200 万个字符，也在 Search 一批 1600 万个字符的上限内。先 `ApplyBatch`，然后 `Publish`，最后写检查点。 [索引同步代码](../../../samples/Lab/MS.Microservice.Lab.Persistence/Tools/LabSearchProjection.cs) · [重启扫描](../../../samples/Lab/MS.Microservice.Lab/Application/Tools/LabSearchRecovery.cs)

```mermaid
---
config:
    sequence:
        actorMargin: 24
        width: 108
        mirrorActors: false
---
sequenceDiagram
    accTitle: 搜索索引发布后保存检查点
    participant D as 文档登记
    participant T as 同步作业
    participant I as 搜索索引
    T->>D: 从检查点读一页
    D-->>T: 返回更新或墓碑
    T->>I: ApplyBatch 缓冲写入
    T->>I: Publish 提交并刷新
    I-->>T: 发布完成
    T->>D: 推进检查点
    Note over D,T: 检查点丢失时重放这一页
```

如果写到半页时失败，先关闭索引实例，丢弃没有发布的写入，下一次从原位置重放。假如发布已经成功，只是没来得及保存检查点，重放的版本和内容指纹一致，索引会认出已经写过的记录。文件撤回和搜索结果刷新之间因此可能隔一轮同步。

## 丢掉索引以后做一次重建

停机移走已经发布过记录的活动目录，再启动时查询会得到 503。要修复，先停止 Lab，再运行下面的命令。它读取当前登记，包括删除版本，写进新目录，整轮写完才一起切换活动目录和检查点。重启后用原来的用户名和词条查一遍，核对报告和附录都没有再出现。原来的分页游标会得到 409，查询需要从第一页重新取。

```powershell
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -c Release -- --context search-rebuild --database $db --index-directory $index
```

上一个目录还可用时，停机后可以将命令里的 `search-rebuild` 换成 `search-rollback`。它先从旧目录记下的检查点重放后来提交的变更，再切回去。旧目录已经损坏时，仍用重建命令。宿主运行期间持有登记库旁的独占锁，重建和回切也要先拿到同一把锁。 [重建和回切实现](../../../samples/Lab/MS.Microservice.Lab.Persistence/Tools/LabSearchProjection.cs) · [迁移命令](../../../samples/Lab/MS.Microservice.Lab.DatabaseMigrator/Program.cs)

自动化测试在发布后用 SQLite 触发器阻断检查点，重启确认重放不丢结果。另一条 Lab 流程撤回文件、移走活动索引目录，重建后再核对 Scope、旧游标和旧目录回切。 [失败重放测试](../../../test/MS.Microservice.Lab.Tests/Tools/LabSearchProjectionTests.cs) · [Lab 重建测试](../../../test/MS.Microservice.Lab.Tests/Tools/TaskSearchCatalogApiTests.cs)

```powershell
dotnet test test/MS.Microservice.Search.Tests -c Release
dotnet test test/MS.Microservice.Lab.Tests -c Release --filter 'FullyQualifiedName~TaskSearch|FullyQualifiedName~LabSearchProjection|FullyQualifiedName~FileToolsApiTests'
```
