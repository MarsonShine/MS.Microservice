# 教育图像场景

此类库属于 samples/AI，依赖 AI.Core、AI.Qwen 和通用 Core。命名空间由
MS.Microservice.AI.Core.Images 改为 MS.Microservice.Samples.EducationalImages，无兼容转发。
通用 AI 组件不依赖此场景。QuestionGeneration Harness 仍是共享可选包。

引用本项目后，先注册 AddMicroserviceAI(...).AddQwen()，再调用
services.AddImagePromptPipeline()；需要参考图编辑时额外调用 services.AddQwenEducationalImages()。
场景测试位于 test/MS.Microservice.Samples.EducationalImages.Tests。
所有密钥由宿主配置注入；仓库快速启动不需要 AI 账号。
# MS.Microservice.AI — Image Generation Pipeline

英语教学卡片图片 Prompt 生成类库。将原始文本输入（单词、短语、句子）转换为高质量的生图 prompt，支持两路输出：

- **Rich prompt** — 含完整约束、否定词、语义分析，存入数据库用于追溯
- **Safe prompt** — 纯正向、零敏感词，直接发送给文生图 API

该模块已集成到 `MS.Microservice.AI.Core` 框架中，与现有的 `IAIImageGenerationClient` / `IAIImageGenerationProvider` 体系无缝协作。

---

## 与框架的集成架构

普通生图分两步。教育图像示例先调用 Chat 模型规划画面，再把生成的 Safe Prompt 交给图片模型。两个模型按各自的 scenario 配置。

```mermaid
---
config:
  flowchart:
    rankSpacing: 28
    nodeSpacing: 28
    padding: 10
---
flowchart TD
    accTitle: 教育图像示例使用的两条模型路由
    orchestrator["ImageGenerationOrchestrator"]
    pipeline["WordImagePromptPipeline<br/>组装 Prompt"]
    planner["PlanGeneratorClient<br/>请求视觉计划"]
    chat(["Chat 模型<br/>ImagePromptPlanning"])
    imageClient["IAIImageGenerationClient<br/>请求生成图片"]
    imageModel(["ImageGeneration 模型<br/>Default"])

    orchestrator -->|先规划| pipeline
    pipeline --> planner --> chat
    orchestrator -->|再用 Safe Prompt 生图| imageClient
    imageClient --> imageModel

    classDef model fill:#e1f2ee,stroke:#287563,color:#123c33
    class chat,imageModel model
```

两条路由都由 AI.Core 的 `IAIModelResolver` 解析模型，再由 `IAIProviderFactory` 取得对应的 provider。编排器将图片和两份 Prompt 一起返回给宿主。

**关键集成点：**

| 层级 | 组件 | 作用 |
|---|---|---|
| **编排层** | `ImageGenerationOrchestrator` | 一站式：文本 → prompt → 图片（教育图片应用层） |
| **Prompt 层** | `WordImagePromptPipeline` | LLM 视觉规划 + prompt 构建 |
| **Chat 路由** | `IChatClient` → `RoutingAIChatClient` | 通过 scenario `ImagePromptPlanning` 解析 LLM 模型 |
| **Image 路由** | `IAIImageGenerationClient` → `RoutingAIImageGenerationClient` | 通过 scenario `Default` 解析生图模型 |
| **参考图编辑** | `IReferenceImageEditClient` → provider adapter | 参考图编辑需 provider adapter（当前由 Qwen 提供） |
| **Provider 层** | `OpenAICompatibleImageGenerationProviderBase` | 调用 `/v1/images/generations` API |

---

## 配置

在 `appsettings.json` 中配置 prompt 规划模型（Chat capability）和图片生成模型（ImageGeneration capability）：

```json
{
  "AI": {
    "DefaultProvider": "OpenAI",
    "Providers": {
      "OpenAI": {
        "ApiKeySecretName": "AI_OPENAI_API_KEY",
        "BaseAddress": "https://api.openai.com/v1/",
        "TimeoutSeconds": 120
      },
      "Qwen": {
        "ApiKeySecretName": "AI_QWEN_API_KEY",
        "BaseAddress": "https://dashscope.aliyuncs.com/compatible-mode/v1/",
        "TimeoutSeconds": 120
      }
    },
    "Models": {
      "Chat": {
        "ImagePromptPlanning": {
          "Provider": "OpenAI",
          "Model": "gpt-4.1-mini",
          "TimeoutSeconds": 60
        }
      },
      "ImageGeneration": {
        "Default": {
          "Provider": "OpenAI",
          "Model": "gpt-image-1",
          "Size": "1024x1024",
          "Quality": "standard"
        }
      }
    }
  }
}
```

### Qwen 参考图编辑配置

参考图编辑是 Qwen-specific 能力，通过 `IReferenceImageEditClient` adapter 提供（需 `AddQwen()`）：

```json
{
  "AI": {
    "Providers": {
      "Qwen": {
        "ApiKeySecretName": "AI_QWEN_API_KEY",
        "BaseAddress": "https://dashscope.aliyuncs.com/compatible-mode/v1/",
        "Endpoints": {
          "MultimodalGeneration": "https://dashscope.aliyuncs.com/api/v1/services/aigc/multimodal-generation/generation"
        }
      }
    },
    "Models": {
      "ImageEdit": {
        "QwenReferenceEdit": {
          "Provider": "Qwen",
          "Model": "qwen-image-edit-plus",
          "Size": "1024*1024",
          "Count": 1
        }
      }
    }
  }
}
```

> **注意**：`AIImageEditRequest` 是通用二进制图片编辑（inpainting / background removal），不承载参考图 URL。
> Qwen 参考图编辑使用独立的 `IQwenImageReferenceEditClient` / `IReferenceImageEditClient`。
> OpenAI-compatible 层是 provider HTTP 复用层（`OpenAICompatibleImageGenerationProviderBase`），不是参考图编辑通道。

### Scenario 说明

| Scenario | Capability | 用途 |
|---|---|---|
| `ImagePromptPlanning` | Chat | LLM 视觉规划（可自定义，传入 `AddImagePromptPipeline("MyScenario")`) |
| `Default` | ImageGeneration | 实际图片生成（可通过 `AIImageGenerationRequest.Scenario` 覆盖） |
| `QwenReferenceEdit` | ImageEdit | Qwen 参考图编辑（需 `AddQwen()` adapter） |

---

## 依赖说明

| 包 | 用途 |
|---|---|
| `Microsoft.Extensions.Logging.Abstractions` | 日志 |
| `MS.Microservice.AI.Abstractions` | AI 能力抽象 |
| `MS.Microservice.AI.Core` | 路由、模型解析 |
| `MS.Microservice.Core` | 核心工具（`DefaultSerializeSetting` 等），**允许依赖** |

### 源码导航

| 要查的内容 | 源码入口 |
| --- | --- |
| 单张卡片如何从文本生成图片 | [生图编排器](ImageGenerationOrchestrator.cs) · [Prompt 管线](WordImagePromptPipeline.cs) · [视觉规划客户端](PlanGeneratorClient.cs) |
| 输入、视觉计划和编辑请求有哪些字段 | [Models](Models/) 中的 [WordImageInput](Models/WordImageInput.cs)、[WordImageVisualPlan](Models/WordImageVisualPlan.cs) 和 [SentenceImageEditDelta](Models/SentenceImageEditDelta.cs) |
| 怎样识别句意、校验和修复画面 | [句子语义分析](Analysis/SentenceSemanticAnalyzer.cs) · [视觉计划处理步骤](Pipeline/) |
| 两份 Prompt 怎样构建和清理 | [Rich Prompt 构建器](Building/EducationalFlashcardPromptBuilder.cs) · [Safe Prompt 构建器](Building/QwenSafePromptBuilder.cs) · [文本清理与归一化](Helpers/) |
| 批量生成如何保持角色和场景一致 | [场景分组](SceneGroupingAgent.cs) · [批量编排器](SentenceImageBatchOrchestrator.cs) · [参考图编辑策略](Building/SentenceImageReferenceEditPolicy.cs) |
| 如何生成局部编辑指令并调用 Qwen | [结构化编辑差异](SentenceEditDeltaAgent.cs) · [编辑 Prompt 构建器](Building/SentenceImageEditPromptBuilder.cs) · [Qwen 适配器](Qwen/QwenReferenceImageEditAdapter.cs) |

## 数据流

以 `Be careful! Don't run in the classroom.` 为例，`Parse` 将输入识别为句子。视觉计划用 `prohibitedAction` 表达要禁止的动作（跑步），用 `warningCue` 表达可见的制止信号（老师举起手掌）。两份 Prompt 共用这份计划。

```mermaid
---
config:
  flowchart:
    rankSpacing: 28
    nodeSpacing: 28
    padding: 10
---
flowchart TD
    accTitle: 课堂禁止句从文本到两份 Prompt 的处理流程
    parse["Parse<br/>得到 WordImageInput"]
    plan["GenerateVisualPlanAsync<br/>得到 WordImageVisualPlan"]
    enrich["Enrich<br/>补全画面约束"]
    validate{"Validate<br/>发现语义缺项？"}
    repair["Repair<br/>修复缺项"]
    merge["Simplify → MergeVisualPlan<br/>精简场景，合并计划"]
    rich(["RichPrompt<br/>供宿主保存或追溯"])
    safe(["SafePrompt<br/>用于请求生图"])

    parse --> plan --> enrich --> validate
    validate -->|有| repair --> merge
    validate -->|无| merge
    merge --> rich
    merge --> safe

    classDef output fill:#e1f2ee,stroke:#287563,color:#123c33
    classDef decision fill:#fff5dd,stroke:#916719,color:#493510
    class validate decision
    class rich,safe output
```

## 双 Prompt 对比

以 `Keep off the grass.` 为例：

| 维度 | Rich Prompt (存 DB) | Safe Prompt (发 Qwen) |
|---|---|---|
| 长度 | ~500 words | ~80 words |
| 风格 | 约束式 ("No...", "Avoid...", "Strictly...") | 纯正向描述 |
| 敏感词 | 包含 (barefoot, injury, violent, sexual...) | 零 |
| 用途 | 调试追溯、审计 | 实际生图 |

### Rich Prompt 片段
> ...No flags, flag symbols, national emblems, political symbols, military elements, maps with borders, violent, sexual, hateful, disturbing, or adult content. All people must wear appropriate footwear — strictly no bare feet...

### Safe Prompt 片段
> A simple 4:3 horizontal illustration in bright cheerful children's storybook style... A child walks beside a grassy lawn while a nearby adult gently signals to stay on the path... The scene takes place in a park path next to a lawn. Recognizable details include paved walkway, green grass area...

---

## 宿主项目集成

### 方式一：一站式编排器（推荐） — 普通生图

使用 `ImageGenerationOrchestrator` 一步完成"文本 → prompt → 图片"的完整流程：

```csharp
// Program.cs — DI 注册
builder.Services.AddMicroserviceAI(builder.Configuration)
    .AddOpenAI()        // 或其他 Provider
    .AddQwen()          // 如需 Qwen 参考图编辑
    .Services
    .AddImagePromptPipeline();

// YourService.cs — 使用
public class FlashcardService
{
    private readonly ImageGenerationOrchestrator orchestrator;

    public FlashcardService(ImageGenerationOrchestrator orchestrator)
    {
        this.orchestrator = orchestrator;
    }

    public async Task<ImageGenerationResult> GenerateCardImageAsync(string wordText)
    {
        return await orchestrator.GenerateFromTextAsync(wordText);
    }
}
```

### 方式二：参考图编辑（基于结构化 EditDelta）

```csharp
// SentenceEditDeltaAgent 写入 member.EditDelta
var agent = provider.GetRequiredService<SentenceEditDeltaAgent>();
await agent.EnrichAsync(group, rows);

// ImageGenerationOrchestrator 执行参考图编辑
var editResult = await orchestrator.GenerateFromReferenceEditDeltaAsync(
    member.EditDelta!, referenceImageUrl);

// editResult.ReusedSourceImage → true 表示复用源图
// editResult.ImageResponse.Images[0].Url → 编辑后的图片 URL
```

### 方式三：批量句子生图（完整流程）

```csharp
// 批量编排器在本次调用中完成分组，再逐行生成图片。
var batchOrchestrator = provider.GetRequiredService<SentenceImageBatchOrchestrator>();
var results = await batchOrchestrator.GenerateBatchAsync(rows);
```

> **注意**：不要在宿主项目中直接注入 `DashScopeService` 做图生图。以下职责留在宿主项目：
> - DB 查询、已有图片 URL 判断
> - OSS/CDN 上传、resize
> - 状态码更新
> 
> AI 模块只返回 `AIImageResponse`、prompt、是否复用源图、是否使用 reference edit。

## 关键设计决策

### 1. 为什么使用 Scenario 而非硬编码 Model

`PlanGeneratorClient` 通过 `AIChatOptions.Scenario` 触发框架的 `IAIModelResolver` 模型解析，而非硬编码模型名。这意味着：

- 与框架其他 capability（Chat, TTS, ImageGeneration）使用**同一配置模式**
- 模型切换只需修改 `appsettings.json`，无需重新编译
- 支持 per-environment 配置（开发/测试用 cheap model，生产用 full model）

```csharp
// 默认 scenario = "ImagePromptPlanning"
services.AddImagePromptPipeline();

// 或使用自定义 scenario
services.AddImagePromptPipeline("MyCustomImagePlanner");
```

### 2. 为什么 Safe Prompt 不能简单去掉否定词

Qwen/DashScope 的内容审核是基于 prompt **文本本身**做关键词扫描的，不看语义意图。以下 prompt 仍然会被拦截：

```
Do not show any violence, blood, or weapons.
```

因为 `violence`, `blood`, `weapons` 三个词出现在了文本中，即使前面有 "Do not show"。

`QwenSafePromptBuilder` 使用 `PromptSanitizer` 完全剔除所有敏感词，并用 `CleanNegativeLanguage` 将否定约束转换为正向描述。

### 3. 为什么 LLM Planner + 确定性规则

LLM 规划的视觉计划可能遗漏关键语义元素（例如忘记画禁止动作、忘记画制止线索）。`VisualPlanEnricher` 用正则表达式检测句子类型，强制注入缺失的 `mustShow`/`mustNotShow` 约束。`VisualPlanValidator` 在 prompt 组装前做最终检查，`VisualPlanRepairer` 自动修复问题。

### 4. 为什么需要 IPlanGeneratorClient 抽象

将 LLM 调用抽象为接口的好处：
- 类库不依赖 `Azure.AI.OpenAI` / `OpenAI.Chat` 等重型包
- 可替换 LLM 提供商（Azure OpenAI → 其他）
- 单元测试可用 mock 实现

### 5. 为什么引入 ImageGenerationOrchestrator

`ImageGenerationOrchestrator` 将"prompt 规划"和"图片生成"两个步骤编排为一个原子操作：

| 无编排器 | 有编排器 |
|---|---|
| 手动调用 `WordImagePromptPipeline` → 得到 prompt | `orchestrator.GenerateFromTextAsync(text)` → 得到图片 |
| 手动构建 `AIImageGenerationRequest` → 调用 `IAIImageGenerationClient` | 一站式调用，统一的错误处理和 fallback |
| 需自行管理 rich prompt 存储 | `ImageGenerationResult` 同时返回 rich prompt + 图片 |

### 6. 反冗余设计（Anti-Clutter Design）

为避免生成图片中出现过多无关元素（如多个娱乐设施、不应出现的黑板等），系统引入了多层防护：

| 层级 | 机制 | 说明 |
|---|---|---|
| **LLM Prompt** | Rule 9, 12, 13, 16 | 黑板仅限教室场景、安全句仅选一个焦点、settingCues 1-3 个、cue 是环境描述不是主体 |
| **LLM Prompt** | Example 2 | 提供"Be careful! Play safely."正确示例：仅滑梯一个游乐设施，无黑板 |
| **VisualPlanEnricher** | 归一化 | `NormalizeList(plan.SettingCues, 1)` — 无论 LLM 返回几个 cue，最多保留 1 个 |
| **VisualPlanSceneSimplifier** | 关键词剔除 | `SimplifySettingCues()` 剔除 ClassroomCueKeywords（board/blackboard/desk…）和 ClutterCueKeywords（basketball/swing/poster…），仅保留 1 个 `PrimaryEnvironmentAnchor`（slide/road/bench…） |
| **VisualPlanSceneSimplifier** | MustShow 精简 | 剔除 clutter 关键词；安全句额外过滤 "multiple equipment" / "several" / "various" |
| **VisualPlanSceneSimplifier** | SupportingVisual 精简 | 非教室句剔除教室关键词；无关 clutter 剔除 |
| **VisualPlanSceneSimplifier** | MustNotShow 注入 | 非教室句注入 blackboard/whiteboard/classroom board；所有句注入 extra playground equipment / unrelated sports balls / decorative props |
| **QwenSafePromptBuilder** | `.Take(2)` | Safe prompt 中 settingCues 最多保留 2 个 |
| **EducationalFlashcardPromptBuilder** | minimal props | "every object must contribute to understanding" 约束 |

`VisualPlanSceneSimplifier` 是管线 Step 3（紧随 Enrich → Validate → Repair 之后），作为最后一道确定性防线，在 prompt 组装前确保场景简洁、聚焦、无多余元素。

### 7. 场景分组与批量生成（Scene Grouping & Batch Generation）

批量入口 `GenerateBatchAsync(rows)` 用 `SceneGroupingAgent.GroupAsync` 分组，再用 `SentenceImageReferenceEditPolicy.ShouldUseReferenceEdit` 选择组内生图策略。对话组可以沿用参考图，安全规则组逐行独立生图。

```mermaid
---
config:
  flowchart:
    rankSpacing: 28
    nodeSpacing: 28
    padding: 10
---
flowchart TD
    accTitle: 批量生图的分组来源与组内生成策略
    preset["有 SceneGroupId<br/>使用指定分组"]
    inferred["无 SceneGroupId<br/>由 LLM 分组"]
    policy{"组内允许<br/>参考图编辑？"}
    first["首行文生图<br/>取得参考图 URL"]
    ready{"后续行有参考图<br/>和有效 EditDelta？"}
    edit(["按 EditDelta 编辑参考图"])
    independent(["独立文生图<br/>附上当前行的场景上下文"])

    preset --> policy
    inferred --> policy
    policy -->|允许| first --> ready
    policy -->|不允许| independent
    ready -->|有| edit
    ready -->|缺少| independent

    classDef output fill:#e1f2ee,stroke:#287563,color:#123c33
    classDef decision fill:#fff5dd,stroke:#916719,color:#493510
    class policy,ready decision
    class edit,independent output
```

预分配组的 `Confidence` 为 1.0。分组结果把置信度低于 0.6 的组中所有行号列入 `UncertainRowIds`。批量入口读取本次分组返回的 `member.EditDelta`。默认分组器未填这个字段时，后续行也走独立生图分支。

**配置方式**：`AddImagePromptPipeline()` 自动注册 `SceneGroupingAgent` 为 Singleton。`SentenceEditDeltaAgent` 和 `SentenceImageBatchOrchestrator` 均为 Transient。

### 8. 组件接口概览

| 类型 | 生命周期 | 职责 |
|---|---|---|
| `IPlanGeneratorClient` → `PlanGeneratorClient` | Singleton | LLM 视觉规划（alphabet / visual plan） |
| `ISceneGroupingAgent` → `SceneGroupingAgent` | Singleton | LLM 句子场景分组 |
| `WordImagePromptPipeline` | Transient | 文本解析 → 视觉规划 → prompt 构建 |
| `SentenceEditDeltaAgent` | Transient | 结构化编辑 Delta 注入（LLM → EditDelta） |
| `ImageGenerationOrchestrator` | Transient | 一站式：文本 → prompt → 图片 / delta → 参考图编辑 |
| `SentenceImageBatchOrchestrator` | Transient | 批量句子生图编排（场景分组 + 参考图编辑） |

### 9. 结构化参考图编辑数据流（SentenceEditDeltaAgent）

以把盒子换成苹果为例。宿主先用 `SentenceEditDeltaAgent.EnrichAsync(group, rows)` 比较组内首行和目标行，再把目标成员的 `EditDelta` 和参考图 URL 传给 `GenerateFromReferenceEditDeltaAsync`。

```mermaid
---
config:
  flowchart:
    rankSpacing: 28
    nodeSpacing: 28
    padding: 10
---
flowchart TD
    accTitle: 单次参考图编辑如何选择编辑或复用源图
    delta["EnrichAsync<br/>写入 member.EditDelta"]
    eligible{"置信度 ≥ 0.6<br/>且仅一项具体改动？"}
    prompt["BuildPrompt<br/>Only edit: box -> apple."]
    adapter["EditReferenceAsync<br/>调用 Qwen 适配器"]
    edited(["返回编辑后的图片"])
    reuse(["复用源图 URL"])

    delta --> eligible
    eligible -->|是| prompt --> adapter
    eligible -->|否| reuse
    adapter -->|成功| edited
    adapter -->|调用抛出异常| reuse

    classDef output fill:#e1f2ee,stroke:#287563,color:#123c33
    classDef decision fill:#fff5dd,stroke:#916719,color:#493510
    class eligible decision
    class edited,reuse output
```

`SentenceImageEditPromptBuilder.CanUseReferenceEdit` 检查置信度和具体改动的数量。通过检查后，编排器需要已注册的 `IReferenceImageEditClient`，缺少适配器会在发送请求前抛出 `InvalidOperationException`。

**关键特性**：
- 不依赖旧 `GenerateReferenceEditPromptsAsync` / `GenerateReferenceEditNegativePrompt` / `BuildImageEditContext`
- 不依赖 `MeaningHint` 文本解析
- 不依赖 `SentenceImageReferenceContext`
- 结构化 JSON delta，可审计、可调试
- 编辑失败自动回退到复用源图

## 依赖

| 包 | 用途 |
|---|---|
| `Microsoft.Extensions.Logging.Abstractions` | 日志 |
| `Microsoft.Extensions.AI.Abstractions` | `IChatClient`, `ChatMessage`, `ChatOptions` |
| `MS.Microservice.AI.Abstractions` | `AIChatOptions`, `IAIImageGenerationClient`, `AIImageGenerationRequest`, etc. |
| `MS.Microservice.AI.Core` | `RoutingAIChatClient`, `RoutingAIImageGenerationClient`, `IAIModelResolver` |

`IPlanGeneratorClient` 的默认实现 `PlanGeneratorClient` 已内置在 Core 项目中。宿主项目无需额外提供实现。
