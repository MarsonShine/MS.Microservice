using System.ComponentModel.DataAnnotations;
using MS.Microservice.Localization;
using MS.Microservice.Localization.AspNetCore;

namespace MS.Microservice.Reference.Web.Localization.Requests;

internal sealed class RequestResource;

internal sealed class QueryRangeAttribute(int minimum, int maximum) : RangeAttribute(minimum, maximum)
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        var result = base.IsValid(value, validationContext);
        if (result is null || validationContext.GetService(typeof(PlatformLocalizationOptions)) is null)
        {
            return result;
        }

        var message = PlatformText<RequestResource>.Get(validationContext, "Range", result.ErrorMessage,
            validationContext.DisplayName, Minimum, Maximum);
        return new ValidationResult(message, result.MemberNames);
    }
}
