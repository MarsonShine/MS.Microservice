# 三个可以在 Lab 里动手的实验

先上传一份有坏行的商品 CSV，记下后台任务的地址。出错的行会进报告，已提交的批次能从导入统计里查到。走完一次导入和导出，就能看到何时可以下载结果。 [后台 CSV](../MS.Microservice.Tasks/docs/data-transfer-jobs-design.md)

接着停一次 RabbitMQ。创建档案后记下消息 ID，恢复 RabbitMQ 后再查同一个 ID。对照 Outbox 留下的 `Published`、Inbox 留下的 `Processed`，再看消费 ACK 为什么要等事务提交后才发送。 [消息状态查询](../MS.Microservice.Messaging/docs/lab-message-status-design.md)

最后在文档登记里留下一笔替换或删除，再做一次离线索引重建。新目录应该恢复当前文档，被撤下的文档继续保持撤下。 [从登记恢复索引](../src/MS.Microservice.Search/docs/index-synchronization-design.md)
