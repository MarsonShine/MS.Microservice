using Microsoft.Extensions.AI;

namespace MS.Microservice.AI.Abstractions;

/// <summary>为标准聊天选项补充服务端路由、请求跟踪和 Schema 约束。</summary>
/// <remarks>只从受信任的宿主配置选择路由，模型输出和业务正文不得改写这些字段。</remarks>
public sealed class AIChatOptions : ChatOptions
{
    public AIChatOptions()
    {
    }

    private AIChatOptions(AIChatOptions source) : base(source)
    {
        Provider = source.Provider;
        Scenario = source.Scenario;
        RequestId = source.RequestId;
        Timeout = source.Timeout;
        Strict = source.Strict;
    }

    /// <summary>指定供应商时必须同时设置 <see cref="ChatOptions.ModelId"/>。</summary>
    public string? Provider
    {
        get; init;
    }

    /// <summary>未指定模型时按场景选择配置，未匹配的场景使用 Default。</summary>
    public string? Scenario
    {
        get; init;
    }

    /// <summary>标识本次本地调用，供异常和成本报告关联。</summary>
    public string? RequestId
    {
        get; init;
    }

    /// <summary>覆盖供应商的单次调用超时。</summary>
    public TimeSpan? Timeout
    {
        get; init;
    }

    /// <summary>指定模型是否必须严格遵循具名 JSON Schema。只对 Schema 输出有效。</summary>
    public bool Strict { get; init; } = true;

    /// <inheritdoc/>
    public override AIChatOptions Clone() => new(this);
}
