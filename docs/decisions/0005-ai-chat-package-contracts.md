# 0005　七个 AI 包统一升级到 MEAI 契约

状态：已采纳

日期：2026-12-24

## 背景

GitHub Packages 的首批 AI 包版本为 `0.1.0`。P1（`e925102`）把聊天接口改成 Microsoft.Extensions.AI（MEAI）契约。此前的应用需要改源码并重新编译。P3 又删除了四个 Provider 共用的内部聊天基类。即使 Provider 的公开签名没有变化，把旧 Provider 与新 Core 混装仍会触发 `TypeLoadException`。见[混装验证](../validation/T-20261224-MEAI-SDK/summary.md)。

## 决策

- 将 `MS.Microservice.AI` 下的 Abstractions、Core、QuestionGeneration、OpenAI、Azure、DeepSeek、Qwen 作为一组，首个 MEAI 主版本定为 `1.0.0`。这七个项目显式引用同一个 `AIChatVersionPrefix`。AgentHarness、Threading 和其他组件保留各自的版本策略。
- GitHub Packages 按项目版本打包。NuGet 发布标签继续统一指定整份清单的版本，包括预发布后缀。含这组 AI 包的标签不能回到旧主版本。部署时选择相同版本的契约、Core、实际使用的 Provider 和出题包，保存上一组完整产物供回退。
- 固定的 .NET 11 基线保留 `3a48c1b`。逐条审查[原始差异](../validation/T-20261224-MEAI-P5-API/summary.md#historical)后，只有 Abstractions、Core、QuestionGeneration 按首次引入 MEAI 公共契约的 `e925102` 验收。四个 Provider、Threading 及其他受保护包继续对照原基线。历史检查仍可独立运行并返回非零退出码。

## 否决方案

保留旧聊天入口会让宿主继续依赖两套契约。把全部包的基线移到迁移结束时的提交会丢掉其他组件的历史保护。按诊断编号或数量放行也会漏掉同类的新破坏。

## 后果

项目引用生成的 NuGet 依赖规定最低版本。旧包的依赖声明无法追溯修改，不能依靠还原成功判断混装安全。宿主按[升级指南](../../MS.Microservice.AI/README.md#chat-api-migration)锁定并核对整组版本。公开 API 门禁、独立应用消费和回退演练分别验证不同的风险。

## 复审条件

新增 AI 发布包、改变包之间的依赖边界、再次有意破坏 API 或调整版本策略时，复核[发布清单](../../build/module-tools.ps1)、[受保护包及基线](../../build/api-baseline.json)和升级路径。
