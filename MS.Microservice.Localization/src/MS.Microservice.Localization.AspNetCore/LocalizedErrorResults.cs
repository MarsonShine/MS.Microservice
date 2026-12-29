using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using MS.Microservice.AspNetCore;
using MS.Microservice.Core.Functional;

namespace MS.Microservice.Localization.AspNetCore;

public static class LocalizedErrorResults
{
    /// <summary>按资源键格式化公开错误标题，保留原有状态码、错误码和公开明细。</summary>
    /// <remarks>未指定键或找不到资源时沿用原始标题。4xx 的原始标题和明细必须可公开。</remarks>
    public static IResult ToProblem(Error error, IStringLocalizer resources, string? resourceKey, params object[] arguments)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(resources);

        var title = resourceKey is null ? null : resources[resourceKey, arguments];
        return ApplicationErrorResults.ToProblem(error.Code,
            title is { ResourceNotFound: false } ? title.Value : error.Message, error.Details);
    }

    internal static void LocalizeServerError(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        if (problem.Status is not (>= 500 and < 600))
        {
            return;
        }

        var resources = context.HttpContext.RequestServices.GetRequiredService<IStringLocalizer<SharedResource>>();
        var title = resources[SharedResource.UnexpectedError];
        problem.Title = title.ResourceNotFound ? "An unexpected error occurred." : title.Value;
        problem.Detail = null;
        problem.Extensions.Remove("details");
    }
}
