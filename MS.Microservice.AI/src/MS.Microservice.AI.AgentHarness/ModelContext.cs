using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>只把领域明确允许的事实交给模型。验收和核对仍使用原始观察，不能用模型看到的摘要替代。</summary>
internal static class ModelContext
{
    // 只为当前允许展示的工具生成描述。投影不可用时返回 null，调用方须在派发前停止。
    internal static ModelInput? Build(AgentDefinition definition, AgentContext context, ModelFormat format)
    {
        var visible = Project(definition, context);
        if (visible is null)
        {
            return null;
        }

        var tools = visible.AvailableTools.Select(name =>
        {
            var tool = definition.Tools[name];
            return new ToolDescription(name, tool.Contract.Description, tool is MutationTool ? "write" : "read")
            {
                ArgumentSchema = tool.Contract.ArgumentSchema
            };
        });
        return new ModelInput(visible, [.. tools], format);
    }

    // 选择器可读已授权的原件，但只能选取现有步号。保留原编号，模型才能引用可供验收器核对的事实。
    private static AgentContext? Project(AgentDefinition definition, AgentContext context)
    {
        try
        {
            var selected = definition.SelectEvidence?.Invoke(context)?.ToHashSet();
            if (definition.SelectEvidence is not null && (selected is null || !selected.IsSubsetOf(
                context.Observations.Select(item => item.Number).Concat(context.Writes.Select(item => item.Number)))))
            {
                return null;
            }

            var reads = context.Observations.Where(Include).Select(item =>
            {
                var contract = definition.Tools[item.Request.ToolName].Contract;
                var argument = contract.ModelArgument?.Invoke(item.Request.Query) ?? string.Empty;
                return new ToolObservation(item.Number, new ReadTool(contract.Name, argument),
                    VisibleValue(contract, item.Value), item.ToolVersion);
            });
            var writes = context.Writes.Where(Include).Select(item => new WriteObservation(item.Number, Guid.Empty,
                item.Tool, item.ToolVersion, VisibleValue(definition.Tools[item.Tool].Contract, item.Value)!));

            // 反馈可能引用私有原文。只提示需要修正，不直接转发验收器的说明。
            var feedback = context.Feedback is null ? null : "请按约定的动作格式重新核对可见事实和引用步骤。";
            return new AgentContext(context.Goal, context.AvailableTools, [.. reads], feedback)
            {
                Writes = [.. writes]
            };

            bool Include(AgentStep step) => selected is null || selected.Contains(step.Number);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    // 没查到记录时保留空值。未声明可见字段或投影失败时，绝不能回退到原文。
    private static string? VisibleValue(ToolContract contract, string? value)
    {
        var project = contract.ModelValue ?? throw new InvalidOperationException("工具未声明模型可见字段。");
        if (value is null)
        {
            return null;
        }

        return project(value) ?? throw new InvalidOperationException("工具没有提供可公开的结果。");
    }
}
