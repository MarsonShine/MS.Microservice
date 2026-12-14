using System.Reflection;
using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace MS.Microservice.Swagger;

internal sealed class ConfigureSwaggerGenOptions(IOptions<SwaggerOptions> options, IApiVersionDescriptionProvider? versions = null) : IConfigureOptions<SwaggerGenOptions>
{
    private readonly SwaggerOptions _options = options.Value;

    public void Configure(SwaggerGenOptions swaggerGenOptions)
    {
        ArgumentNullException.ThrowIfNull(swaggerGenOptions);

        if (!_options.IsEnabled)
        {
            return;
        }

        if (versions is null)
        {
            AddDocument(_options.DocumentName, _options.DocumentVersion);
        }
        else
        {
            foreach (var description in versions.ApiVersionDescriptions)
            {
                AddDocument(description.GroupName, description.ApiVersion.ToString());
            }
        }

        void AddDocument(string name, string version) =>
            swaggerGenOptions.SwaggerDoc(name, new OpenApiInfo { Title = _options.DocumentTitle, Version = version });

        if (_options.EnabledSecurity)
        {
            swaggerGenOptions.ApplyBearerAuthorization();
        }

        var xmlCommentsPath = ResolveXmlCommentsPath(_options);
        if (xmlCommentsPath is not null)
        {
            swaggerGenOptions.IncludeXmlComments(xmlCommentsPath);
        }
    }

    internal static string? ResolveXmlCommentsPath(SwaggerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrWhiteSpace(options.SwaggerXmlFile))
        {
            var explicitPath = Path.IsPathRooted(options.SwaggerXmlFile)
                ? options.SwaggerXmlFile
                : Path.Combine(AppContext.BaseDirectory, options.SwaggerXmlFile);

            return File.Exists(explicitPath) ? explicitPath : null;
        }

        var entryAssemblyName = Assembly.GetEntryAssembly()?.GetName().Name;
        if (string.IsNullOrWhiteSpace(entryAssemblyName))
        {
            return null;
        }

        var defaultPath = Path.Combine(AppContext.BaseDirectory, $"{entryAssemblyName}.xml");
        return File.Exists(defaultPath) ? defaultPath : null;
    }
}
