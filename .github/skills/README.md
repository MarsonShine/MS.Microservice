# Project Skills

Copilot 从这里发现项目技能。未安装插件的协作者可以直接使用[本地 C# 审查入口](csharp-dotnet-code-checklist/SKILL.md)，无需检出 ai-skills。已使用同名插件技能时无需再加载项目副本。

| 技能 | 来源 | 同步版本 | 说明 |
| --- | --- | --- | --- |
| `csharp-dotnet-code-checklist` | ai-skills `skills/csharp-dotnet-code-checklist` | `0.2.0+codex.20261214000200`，2026-12-14 | 仅分发审查入口、参考资料和采集脚本 |
| `baoyu-translate` | [baoyu-skills](https://github.com/JimLiu/baoyu-skills#baoyu-translate) | 1.56.1（入口声明） | 第三方，不在此仓库修改 |
| `baoyu-url-to-markdown` | [baoyu-skills](https://github.com/JimLiu/baoyu-skills#baoyu-url-to-markdown) | 1.56.1（入口声明） | 第三方，不在此仓库修改 |
| `mcp-builder` | 上游未确认（自带 LICENSE.txt） | 未确认 | 第三方，不在此仓库修改 |
| `prompt-builder` | 上游未确认 | 未确认 | 第三方，不在此仓库修改 |
| `skill-creator` | 上游未确认（自带 LICENSE.txt） | 未确认 | 第三方，含评测脚本，不在此仓库修改 |

审查技能的评测用例只在 ai-skills 的 `skills/csharp-dotnet-code-checklist/evals/` 维护。重放结果放在该仓库的 `workspaces/` 下，并记录基线提交。

## 同步规则

1. 自研技能只在 ai-skills 修改。同步时排除技能根目录的 `evals/`，更新上表。在 ai-skills 根目录运行 `python -B -X utf8 scripts/check_skill_catalog.py --projects ../MS.Microservice ../Books` 核对分发内容。
2. 第三方技能不在此仓库内修改；替换时记录来源和日期。
3. 删除技能前先确认没有文档、工作流或指令文件引用它。

## 宿主限制

两个 baoyu 技能依赖首次交互配置，网页转换还需浏览器。仅在对应能力可用且用户要求该工作流时使用。第三方 skill-creator 的 Claude 工具和并行评测流程不作为 Codex 默认要求。mcp-builder 面向 Python 和 TypeScript，其十题评测不应用到普通 .NET 任务。prompt-builder 仅用于 Copilot 的 .prompt.md。
