using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>只把业务方明确允许公开的内容发给模型，原始资料留给脚本和验收器核对。</summary>
internal static class ModelContext
{
    // 只介绍当前用户能看到的工具。如果无法确定哪些内容可以公开，返回 null，阻止这次请求。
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

    // 筛选时保留原步号。比如删去第 2 步后，第 4 步仍是第 4 步，否则验收器会查错证据。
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

            // 修改意见里可能引用原始资料，因此只提醒模型重新核对，不转发具体意见。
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

    // 查无记录时可以告诉模型结果为空。如果是提取公开字段失败，绝不能改发完整原文。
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
