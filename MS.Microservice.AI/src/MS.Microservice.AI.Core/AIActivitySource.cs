using System.Diagnostics;

namespace MS.Microservice.AI.Core;

/// <summary>提供 AI 调用的跟踪源。宿主可按名称 <c>MS.Microservice.AI</c> 订阅活动。</summary>
public static class AIActivitySource
{
    /// <summary>获取各供应商共享的跟踪源。单次请求结束时只释放本次活动。</summary>
    public static ActivitySource Instance { get; } = new("MS.Microservice.AI");
}