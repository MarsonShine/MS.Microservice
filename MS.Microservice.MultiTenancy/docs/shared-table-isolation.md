# 共享表中的租户隔离

同一个笔记编号可以属于两个团队。请求选中的团队先要通过成员目录验证，然后才可以构造访问笔记表的上下文。无租户的作用域读取 `TenantId` 会抛出异常。

<div class="diagram-scroll" markdown="1" role="region" aria-label="租户笔记读写时序图，可横向滚动" tabindex="0">

```mermaid
sequenceDiagram
    participant Client as 客户端
    participant Middleware as TenantMiddleware
    participant Directory as TenantDirectory
    participant Store as TenantNotes
    participant DB as SQLite
    Client->>Middleware: 已认证身份与租户选择
    Middleware->>Directory: 查发行方、主体和租户成员
    alt 校验通过
        Middleware->>Store: 绑定 TenantScope 后执行端点
        Store->>DB: 按 TenantId 与 Id 查询或写入
        DB-->>Store: 当前租户的结果
    else 校验失败
        Middleware-->>Client: 400、401 或 403
    end
```

</div>

图中只有认证后的租户笔记端点会绑定作用域。健康检查等端点绕过选择逻辑，在这些端点内解析租户上下文会因缺少绑定而失败。中间件读取已认证身份的主体声明，同时验证声明的发行方，最后按大小写精确匹配目录中的成员。跨发行方使用相同主体字符串不会继承授权。[解析中间件](../src/MS.Microservice.MultiTenancy.AspNetCore/TenantResolution.cs)

## 查询与保存各自检查什么

每个 `TenantDbContext` 在构造时取得租户。查询过滤器在执行时读取该上下文实例。宿主先注册逻辑删除等业务过滤器，再调用 `ProtectTenantRows`。已有命名过滤器时，适配器增加租户条件并保留业务条件；已有匿名过滤器时，EF 要求沿用匿名形式，适配器将两个谓词以 `AND` 合并。未指定租户的新实体在跟踪时由值生成器填入租户主键。同步和异步保存都检查新增、修改和删除实体的归属。已跟踪实体的键由 EF 保护；脱离跟踪的更新和删除依靠复合主键在数据库定位行。

Lab 的主键为 `(TenantId, Id)`，父笔记引用 `(TenantId, ParentId)`。例如 south 中只有 `weekly`、north 中只有 `draft`，south 的 `weekly` 不能引用 north 的 `draft`。若 south 也有 `draft`，外键引用的是 south 自己的记录。SQLite 写入连接显式启用外键约束。[EF 保存边界](../src/MS.Microservice.MultiTenancy.EFCore/TenantDbContext.cs) · [笔记模型和表迁移](../../samples/Lab/MS.Microservice.Lab.Persistence/Tools/TenantNotes.cs)

普通租户调用方只获得按笔记编号的仓储方法。Persistence 的规格查询允许 `IgnoreQueryFilters`，EF 批量写入和原始 SQL 也可以绕过跟踪时的校验。Lab 将 `NotesContext` 设为内部类型，仓储不接受这些查询入口。宿主若自行开放类似入口，必须在每条语句中独立实施租户授权和数据库条件。[规格查询实现](../../MS.Microservice.Persistence/src/MS.Microservice.Persistence.EFCore/DbContext/EFCoreQueryableExtensions.cs)

## 缓存和后台执行

读请求先从当前租户取得笔记修订号，再用租户和已认证主体的组合 scope 读缓存。每次写入生成新修订号，其他用户和节点之后请求旧正文时也会先查到新修订号。回源按原修订号查询；并发删除或覆盖时旧修订可能已经消失，此次读取返回 404。缓存工厂创建独立的 DI 作用域，合并请求后仍能完成数据库查询。缓存指标使用固定区域 `tenant-note-v1`。

后台执行器从可信的任务元数据读取已授权的租户，验证租户仍在目录内，再建立新的服务作用域。回调完成或抛异常后释放租约和作用域。作业生产者需要在接收作业时校验身份与租户，不能将客户端提供的选择值直接写入可信元数据。追踪默认省略租户 ID，宿主可显式启用 `TraceTenantId`。[后台执行器](../src/MS.Microservice.MultiTenancy.AspNetCore/TenantJobRunner.cs) · [Lab 端点](../../samples/Lab/MS.Microservice.Lab/Infrastructure/Labs/TenantNotesLab.cs)

## 首次迁移和已有文件

迁移器在事务内识别专用数据库，创建表、复合索引及 schema 标记。已有同版本文件可重复运行。发现其他应用或已有未归属表时，迁移中止并保留文件。宿主使用只允许打开已有文件的 SQLite 连接；迁移是启用实验前的独立步骤。[独立迁移入口](../../samples/Lab/MS.Microservice.Lab.DatabaseMigrator/Program.cs)
