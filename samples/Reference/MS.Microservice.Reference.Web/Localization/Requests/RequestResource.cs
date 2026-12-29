using System.ComponentModel.DataAnnotations;
using System.Resources;

namespace MS.Microservice.Reference.Web.Localization.Requests;

internal sealed class RequestResource
{
    private static readonly ResourceManager Resources = new(typeof(RequestResource));

    // DataAnnotations 每次格式化时读取静态属性，不能缓存首次请求的翻译。
    public static string Range => Resources.GetString(nameof(Range))!;
    internal static string InvalidBody => Resources.GetString(nameof(InvalidBody))!;
    internal static string InvalidKey => Resources.GetString(nameof(InvalidKey))!;
    internal static string DifferentRequest => Resources.GetString(nameof(DifferentRequest))!;
    internal static string ValidationFailed => Resources.GetString(nameof(ValidationFailed))!;
}

internal sealed class QueryRangeAttribute : RangeAttribute
{
    public QueryRangeAttribute(int minimum, int maximum) : base(minimum, maximum)
    {
        ErrorMessageResourceType = typeof(RequestResource);
        ErrorMessageResourceName = nameof(RequestResource.Range);
    }
}
