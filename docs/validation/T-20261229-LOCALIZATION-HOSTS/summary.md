# 本地化宿主接入验收

Reference 默认使用英语，Lab 默认使用简体中文。两者均支持 `Localization:Enabled`，关闭后跳过请求语言协商和通用 5xx 标题替换。Lab 的动态业务明细保留原文。后续功能见[路线图](../../framework-optimization-roadmap.md)。

Release 下通过本地化 19 项、Reference Web 93 项、Lab 的 Web、Controller 和 ToolDemo 筛选测试 159 项、架构 47 项，共 318 项，无跳过。静态核对 Lab 31 个资源键及占位符。未执行全仓测试。

Lab 最初有 36 项失败，临时目录创建报拒绝访问。将测试进程的 TEMP 和 TMP 指向仓库 artifacts 下的独立目录后，用相同筛选条件重跑通过。
