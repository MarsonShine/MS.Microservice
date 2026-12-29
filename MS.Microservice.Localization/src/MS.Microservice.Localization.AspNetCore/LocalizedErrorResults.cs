using Microsoft.AspNetCore.Http;
using MS.Microservice.AspNetCore;
using MS.Microservice.Core.Functional;

namespace MS.Microservice.Localization.AspNetCore;

public static class LocalizedErrorResults
{
    /// <summary>按资源键格式化公开错误标题，保留原有状态码、错误码和公开明细。</summary>
    /// <remarks>未指定键或找不到资源时沿用原始标题。4xx 的原始标题和明细必须可公开。</remarks>
    public static IResult ToProblem<T>(HttpContext context, Error error, string? resourceKey, params object[] arguments)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(context);
        var title = resourceKey is null ? error.Message
            : PlatformText<T>.Get(context.RequestServices, resourceKey, error.Message, arguments);
        return ApplicationErrorResults.ToProblem(error.Code, title, error.Details);
    }

    internal static void LocalizeServerError(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        if (problem.Status is not (>= 500 and < 600))
        {
            return;
        }

        problem.Title = PlatformText<SharedResource>.Get(context.HttpContext.RequestServices,
            SharedResource.UnexpectedError, "An unexpected error occurred.");
        problem.Detail = null;
        problem.Extensions.Remove("details");
    }
}
