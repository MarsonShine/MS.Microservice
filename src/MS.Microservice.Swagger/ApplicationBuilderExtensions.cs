using Asp.Versioning.ApiExplorer;
using Swashbuckle.AspNetCore.SwaggerUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using MS.Microservice.Swagger;

namespace Microsoft.AspNetCore.Builder;

public static class ApplicationBuilderExtensions
{
    extension(IApplicationBuilder app)
    {
        public IApplicationBuilder UsePlatformSwagger()
        {
            ArgumentNullException.ThrowIfNull(app);

            var options = app.ApplicationServices.GetRequiredService<IOptions<SwaggerOptions>>().Value;
            if (!options.IsEnabled)
            {
                return app;
            }

            app.UseSwagger(swaggerOptions =>
            {
                swaggerOptions.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
                var prefix = SwaggerPathBuilder.NormalizeRoutePrefix(options.RoutePrefix);
                swaggerOptions.RouteTemplate = SwaggerPathBuilder.BuildRouteTemplate(prefix);
            });

            app.UseSwaggerUI(swaggerUiOptions =>
            {
                var prefix = SwaggerPathBuilder.NormalizeRoutePrefix(options.RoutePrefix);
                swaggerUiOptions.OAuthClientId("msmicroservice-swagger-ui");
                swaggerUiOptions.OAuthAppName("MS.Microservice Swagger UI");
                var versions = app.ApplicationServices.GetService<IApiVersionDescriptionProvider>();
                var title = options.Name ?? options.DocumentTitle;
                if (versions is null)
                {
                    swaggerUiOptions.SwaggerEndpoint(SwaggerPathBuilder.BuildJsonEndpoint(options.DocumentName), title);
                }
                else
                {
                    // Minimal endpoints may be mapped after the middleware is registered.
                    swaggerUiOptions.ConfigObject.Urls = (swaggerUiOptions.ConfigObject.Urls ?? [])
                        .Concat(VersionEndpoints(versions, title));
                }
                swaggerUiOptions.RoutePrefix = prefix;

                if (!string.IsNullOrWhiteSpace(options.CustomJavascriptPath))
                {
                    swaggerUiOptions.InjectJavascript(options.CustomJavascriptPath);
                }

                if (options.IsAuth)
                {
                    swaggerUiOptions.DocExpansion(Swashbuckle.AspNetCore.SwaggerUI.DocExpansion.None);
                    swaggerUiOptions.DefaultModelsExpandDepth(-1);
                }
            });

            return app;
        }
    }

    private static IEnumerable<UrlDescriptor> VersionEndpoints(IApiVersionDescriptionProvider versions, string title)
    {
        foreach (var description in versions.ApiVersionDescriptions)
        {
            yield return new UrlDescriptor
            {
                Name = $"{title} {description.GroupName}",
                Url = SwaggerPathBuilder.BuildJsonEndpoint(description.GroupName)
            };
        }
    }
}
