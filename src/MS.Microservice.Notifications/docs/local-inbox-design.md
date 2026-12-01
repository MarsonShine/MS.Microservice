# 本地站内通知设计

使用方式和参数见[组件 README](../README.md)。该后端以本地文件保存通知及已读时间，适用于由宿主管理私有目录的应用，不提供跨文件事务。

## 用户隔离与不可变写入

owner 目录名为其精确 UTF-8 标识的 SHA-256，不执行大小写、空白或 Unicode 合并。目录散列和随机通知 Id 只承担定位作用，权限仍由宿主从已验证身份检查。正文按纯文本保存，组件不渲染 HTML 或执行 ActionPath。

通知 JSON 为不可变文件，已读状态保存为另一份仅创建一次的 UTC 时间回执。两者复用 Core `LocalFileStorage.WriteNewAsync` 的完整写入与不覆盖发布。同一通知并发标已读保留第一个成功发布的回执，不改写通知正文或创建时间。写入期间的随机点前缀暂存文件不参与查询。目录须可信且稳定，由应用管理；不支持恶意本机进程替换文件，也不提供跨用户业务事务。

## 查询与资源预算

查询扫描 owner 下所有已发布的 JSON 通知，读取独立回执后按 `CreatedAtUtc` 和 Id 倒序分页，计算本次总数与未读数。它不维护第二份索引，因此查询成本随历史条目增长。并发发布或标已读不构成数据库快照，offset 翻页可能重复或跳过。目录未创建时返回空页，不创建目录。

发布在写入前校验单份编码大小；查询同时检查条目数、每份文件大小和累计读取字节，回执也计入累计预算。读取器根据已打开文件的长度检查预算，读满后再探测一个字节确认 EOF；超限报错，不返回截断后的计数。扫描期间只保留最新的 `skip + take` 封候选通知。[分页和缓冲区的前后代码](notification-performance.md)。预算默认值见 README。组件不自动删除历史通知，保留期与离线清理由宿主安排。

## 按通知位置续页

用户先收到 A、B、C，每页显示两封，第一页是 C、B。此时 D 到达列表头部。原来的 `skip: 2` 会跳过 D、C，再次显示 B。游标保留 B 的位置，下一页从严格排在 B 之后的通知开始，因此只显示 A。D 可以在刷新首页时看到。

![D 到达后，按偏移量读到 B、A，按第一页末项 B 的游标只读到 A。](assets/inbox-cursor-pages.svg)

### 比较和扫描顺序

原 `ListAsync` 以 `skip + take` 为候选队列上限。游标入口以 `take` 为上限，两者复用同一遍文件扫描、预算校验、回执解析和最小堆。在统计完一条通知的未读状态后，游标入口再执行下面的判断。[扫描代码](../Inbox/LocalNotificationInbox.cs)

```diff
+ if (before is { } boundary
+     && ComparePosition(notification, boundary.CreatedAtUtc, boundary.Id) >= 0)
+ {
+     continue;
+ }
  if (newest.Count < pageEnd)
  {
      newest.Enqueue(notification, notification);
  }
  else
  {
+     hasMore = true;
      newest.EnqueueDequeue(notification, notification);
  }
```

`ComparePosition` 和堆排序先比较 UTC 创建时间，相同时使用 `String.CompareOrdinal` 比较 Id。负值表示该项严格早于游标，零值就是上页末项。这样即使几十封通知具有同一时间戳，也能沿 Id 经由多页逐一读取。还有符合边界的候选超出本页容量时才发出下一枚游标，恰好一页或没有候选时返回 `null`。

### 游标绑定和并发边界

游标携带格式版本、当前 owner 的目录摘要和上页末项的 UTC ticks、Id。它可以交给同一目录上的新组件实例，续页不依赖锚点文件仍然存在。调用方只需原样传回；格式、版本、时间范围、通知键或所属用户无效时，组件抛出 `ArgumentException`，Lab 返回 400。Lab 从当前登录身份独立取得 owner，只枚举此用户的目录。游标用来标识位置，不是签名或访问凭据。[Lab 入口](../../../samples/Lab/MS.Microservice.Lab/Controller/NotificationToolsController.cs)

| 两次读取之间发生的变化 | 后续页 |
| --- | --- |
| 新通知排在上页末项之前 | 不挤入后续页，已读过的通知不会因此重复。 |
| 后补数据的时间更早，或时间相同且 Id 更小 | 只要实际扫描到，仍可能进入后续页。 |
| 已读回执写入，或已发布条目被保留策略清理 | 总数与未读数反映本次实际扫描到的数据，通知的排序键保持不变。 |

游标没有冻结文件系统快照。每一页仍要完整检查当前用户的通知与回执，`MaximumScanEntries`、`MaximumScanBytes` 和单文件预算继续生效。深页的候选队列无需累积此前页数；总扫描时间仍随收件箱大小增长。[边界与预算回归](../../../test/MS.Microservice.Notifications.Tests/Inbox/LocalNotificationInboxTests.cs) · [HTTP 行为](../../../test/MS.Microservice.Lab.Tests/Tools/NotificationToolsApiTests.cs)

## 失败与取消

方法读取调用方取消并沿用 Core 的原子写入规则。取消在发布之后发生不撤销已保存内容，调用方不得据取消盲目重复发布。读取缺失通知或为另一个 owner 标已读会失败；损坏数据会报告错误，不静默当作未读或空通知。SMTP 接口继续由原有实现提供，本组件通过项目引用复用 Core 文件写入，不引入新的服务项目。

测试覆盖重新创建实例后恢复通知与已读时间、同一 Id 的并发回执、多个 owner、分页排序、实际字节预算、损坏数据、取消以及临时文件排除。
