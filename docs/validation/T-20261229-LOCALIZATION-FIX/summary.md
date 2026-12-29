# 本地化 P0、P1 整改验收

对照改造前的 `aba5e2b` 检查原文，整改从 `033f985` 开始。关闭后平台跳过语言协商，在中英文宿主、独立资源注册和宿主自有语言中间件下验证原始响应。启用时按原因直接查找资源，仅替换平台未知错误的 500 标题。

Release 测试共 482 项通过。Localization 25，AspNetCore 120，Reference Domain 22、Application 12、Web 96，Lab 的 Web、Controller 和 ToolDemo 160，Architecture 47。分阶段复跑不重复计数。

两个本地化模块通过独立源码构建、包消费和发布目录中文卫星程序集检查。Reference.Persistence.Tests、Messaging.FaultWorker 和 Messaging.IntegrationTests 构建通过，未运行容器集成测试或性能基准。

Reference 应用服务移除了旧返回类型和并行入口，旧调用方需迁移并重新编译。关闭行为的验证范围为已覆盖的 HTTP 场景。
