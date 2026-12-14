using Asp.Versioning;
using MS.Microservice.AspNetCore;
using Asp.Versioning.Conventions;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace MS.Microservice.Lab.Hosting;

internal sealed class LabApiVersionConvention : IControllerConvention
{
    internal static void Register(WebApplicationBuilder builder)
    {
        if (builder.Configuration.GetValue<bool>("Http:ApiVersioning:Enabled"))
        {
            builder.Services.AddPlatformApiVersioning(options => options.Conventions.Add(new LabApiVersionConvention()));
        }
    }

    public bool Apply(IControllerConventionBuilder builder, ControllerModel controller)
    {
        var versioned = false;
        foreach (var selector in controller.Selectors)
        {
            if (selector.AttributeRouteModel is { Template: "api/v1/[controller]" } route)
            {
                route.Template = "api/v{version:apiVersion}/[controller]";
                versioned = true;
            }
        }

        if (versioned)
        {
            builder.HasApiVersion(new ApiVersion(1, 0));
        }
        else
        {
            builder.IsApiVersionNeutral();
        }
        return true;
    }
}
