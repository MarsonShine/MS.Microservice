namespace MS.Microservice.AI.QuestionGeneration.AIChat;

/// <summary>分别指定出题、审查和修复使用的聊天场景，供模型解析器选择供应商和模型。</summary>
public sealed class QuestionGenerationOptions
{
    public string DraftScenario { get; set; } = "QuestionGenerationDraft";

    public string ReviewScenario { get; set; } = "QuestionGenerationReview";

    public string RepairScenario { get; set; } = "QuestionGenerationRepair";
}
