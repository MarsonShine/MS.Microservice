using MS.Microservice.MultiTenancy.AspNetCore;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Coravel;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.Core.FeatureManager;
using MS.Microservice.Core.Messaging;
using MS.Microservice.Core.Serialization;
using MS.Microservice.Core.Security.SensitiveData;
using MS.Microservice.Domain;
using MS.Microservice.Infrastructure.Messaging;
using MS.Microservice.Logging.AspNetCore;
using MS.Microservice.Logging.NLog;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Lab.Application.FeatureManager;
using MS.Microservice.Lab.AutofacModules.Extensions;
using MS.Microservice.Lab.Infrastructure.Cors;
using MS.Microservice.Lab.Infrastructure.Extensions;
using MS.Microservice.Lab.Infrastructure.HealthChecks;
using MS.Microservice.Lab.Infrastructure.Labs;
using MS.Microservice.Lab.Infrastructure.Mediator.Behaviors;
using MS.Microservice.AspNetCore.Encryption;
using MS.Microservice.AspNetCore.Auditing;
using MS.Microservice.Lab.Infrastructure.Encryption;
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Tasks.Coravel;
using MS.Microservice.Tasks.Dashboard;
using System.Text.Json;
using Wolverine;

namespace MS.Microservice.Lab.Hosting;

/// <summary>
/// Builds the shared platform pipeline. Only a samples host may opt in to lab endpoints.
/// </summary>
public static class PlatformWebHost
{
    public static WebApplicationBuilder CreateBuilder(string[] args)
        => MS.Microservice.AspNetCore.ServiceHost.CreateBuilder(args);

    public static async Task RunAsync(string[] args, bool enableLabEndpoints)
    {
        var builder = CreateBuilder(args);

        builder.ConfigureMsNLog(options =>
        {
            if (Enum.TryParse<LogLevel>(builder.Configuration["Logging:LogLevel:Default"], true, out var minimumLevel))
            {
                options.MinimumLevel = minimumLevel;
            }
        });

        LabMessaging.Configure(builder, options =>
        {
            options.Discovery.IncludeAssembly(typeof(PlatformWebHost).Assembly);
            options.Discovery.IncludeAssembly(typeof(Entity).Assembly);
            options.Discovery.IncludeAssembly(typeof(ActivationDbContext).Assembly);
            options.Policies.AddMiddleware<LoggingMiddleware>();
            options.Policies.AddMiddleware<ValidatorMiddleware>();
        });

        AddServices(builder, enableLabEndpoints);
        var tenantNotesEnabled = TenantNotesLab.Add(builder, enableLabEndpoints);

        builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory())
            .ConfigureContainer<ContainerBuilder>(containerBuilder =>
            {
                containerBuilder.RegisterPlatformAutofacModule(builder.Configuration);
            });

        var app = builder.Build();
        var corsOptions = app.Services.GetRequiredService<IOptions<CorsOptions>>().Value;

        app.UseForwardedHeaders();
        app.UseMsRequestLogging();

        if (app.Environment.IsDevelopment() || enableLabEndpoints)
        {
            app.UseDeveloperExceptionPage();
        }
        else
        {
            app.UseExceptionHandler();
            app.UseHsts();
        }

        app.UseResponseCompression();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();

        if (corsOptions.IsEnabled)
        {
            app.UseCors(corsOptions.PolicyName);
        }

        app.UseAuthentication();
        if (tenantNotesEnabled)
        {
            app.UseTenantResolution();
            TenantNotesLab.Map(app);
        }
        app.UseAuthorization();
        app.UsePlatformSwagger();
        app.MapPlatformHealthChecks();
        app.MapControllers();
        LabMessaging.Map(app);
        if (enableLabEndpoints)
        {
            app.MapTaskDashboard();
            app.Services.UseSchedulerWithTaskDashboard(scheduler =>
                scheduler.ScheduleTaskCenter().WithDashboardName("持久任务派发"));
        }

        await app.RunAsync();
    }

    private static void AddServices(WebApplicationBuilder builder, bool enableLabEndpoints)
    {
        LabApiVersionConvention.Register(builder);
        builder.Services.AddFeatureToggle(builder.Configuration);
        builder.Services.AddMsRequestLogging();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(PlatformWebHost).Assembly)
            .ConfigureApplicationPartManager(options =>
            {
                options.FeatureProviders.Add(
                    new LabOnlyControllerFeatureProvider(enableLabEndpoints));
            })
            .AddApiDecryptModelBinding(builder.Configuration,
                static models => models.Add(LabApiEncryptionJsonContext.Default.EncryptedEchoRequest))
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
                options.JsonSerializerOptions.Encoder = DefaultSerializeSetting.ChineseEncoder;
                options.JsonSerializerOptions.UseSensitiveValues();
            })
            .AddAutomaticAuditOperations(options => options.ResolveIdentity = context =>
                context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is { } owner
                    ? new(TaskCenterDemo.Scope(owner), owner) : null);

        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        });
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

        FluentValidation.ValidatorOptions.Global.DefaultRuleLevelCascadeMode =
            FluentValidation.CascadeMode.Stop;

        builder.Services.AddCoreServices(builder.Configuration);
        if (enableLabEndpoints)
        {
            builder.Services.AddToolDemoApi();
            builder.Services.AddSingleton<CacheDemo>();
            builder.Services.AddAuditDemo(builder.Environment, builder.Configuration);
            builder.Services.AddSensitiveDataDemo(builder.Environment);
            builder.Services.AddTaskCenterDemo(builder.Environment, builder.Configuration);
            builder.Services.AddOptions<ImageBatchOptions>().Bind(builder.Configuration.GetSection("ImageBatches"));
            builder.Services.AddSingleton<IImageBatchOperation, ImageBatchOperation>();
            builder.Services.AddSingleton<ImageBatchJobs>();
            builder.Services.AddHostedService(provider => provider.GetRequiredService<ImageBatchJobs>());
        }
    }
}
