using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace MS.Microservice.AspNetCore;

/// <summary>Maps stable application error codes to public HTTP responses.</summary>
public static class ApplicationErrorResults
{
    public static IResult ToProblem(string code, string message, IReadOnlyList<string>? details = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(message);

        var status = code switch
        {
            "validation" => StatusCodes.Status400BadRequest,
            "unauthorized" => StatusCodes.Status401Unauthorized,
            "not_found" => StatusCodes.Status404NotFound,
            "conflict" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };
        if (status == StatusCodes.Status500InternalServerError)
        {
            var problem = new UnexpectedProblemDetails();
            problem.Extensions["code"] = "unexpected";
            return Results.Problem(problem);
        }

        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (details is { Count: > 0 })
        {
            extensions["details"] = details.ToArray();
        }

        return Results.Problem(
            statusCode: status,
            title: message,
            extensions: extensions);
    }
}

/// <summary>表示平台为未知错误生成的公开响应，不携带内部异常信息。</summary>
public sealed class UnexpectedProblemDetails : ProblemDetails
{
    public UnexpectedProblemDetails()
    {
        Status = StatusCodes.Status500InternalServerError;
        Title = "An unexpected error occurred.";
    }
}
