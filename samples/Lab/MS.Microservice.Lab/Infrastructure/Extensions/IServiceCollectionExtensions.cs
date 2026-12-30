using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MS.Microservice.AspNetCore;
using MS.Microservice.AspNetCore.Uploads;
using MS.Microservice.Caching;
using MS.Microservice.Caching.Redis;
using MS.Microservice.Core.Identity;
using MS.Microservice.Core.Net.Http;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Infrastructure.Telemetry.Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Lab.Application.Orders;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Identity.Token;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Persistence.EFCore.Repository;
using MS.Microservice.Lab.Infrastructure.Authorizations.Handlers;
using MS.Microservice.Lab.Infrastructure.Authorizations.Requirements;
using MS.Microservice.Lab.Infrastructure.Cors;
using MS.Microservice.Lab.Infrastructure.Filters;
using MS.Microservice.Lab.Infrastructure.Uploads;
using MS.Microservice.Swagger;
using Npgsql;

namespace MS.Microservice.Lab.Infrastructure.Extensions
{
    public static partial class IServiceCollectionExtensions
    {
        extension(IServiceCollection services)
        {
            public IServiceCollection AddCoreServices([NotNull] IConfiguration configuration)
            {
                services
                    .AddCustomMvc(configuration)
                    .AddHealthChecks(configuration)
                    .AddApplicationInfrastructure(configuration)
                    .AddCustomSwagger(configuration)
                    .AddCustomConfiguration(configuration)
                    .AddCustomAuthentication(configuration)
                    ;

                return services;
            }

            public IServiceCollection AddCustomMvc(IConfiguration configuration)
            {
                services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

                services.AddControllers(options =>
                {
                    //options.Filters.Add(typeof(HttpGlobalExceptionFilter));
                }).AddJsonOptions(options =>
                {
                    options.JsonSerializerOptions.WriteIndented = true;
                    // 这里添加自定义json转换器
                    // options.JsonSerializerOptions.Converters.Add(new MyCustomJsonConverter());
                });

                services.AddCorsService(configuration);
                services.AddApplicationCaching(configuration);

                services.AddHttpClient<LogHttpClient>();
                services.AddScoped<FileUploadValidator>();
                services.AddScoped<IUploadStorage, LocalUploadStorage>();

                // 异常处理，可以管道化
                services.AddExceptionHandler<GlobalExceptionHandler>();  // 处理第一个异常
                                                                         //// 管道化
                                                                         //services.AddExceptionHandler<GlobalExceptionHandler2>(); // 紧接着处理第二个异常
                                                                         //services.AddExceptionHandler<GlobalExceptionHandler3>(); // 最后处理第三个异常

                return services;
            }

            public void AddCorsService(IConfiguration configuration)
            {
                ArgumentNullException.ThrowIfNull(configuration);

                var section = configuration.GetSection(CorsOptions.SectionName);
                services.AddOptions<CorsOptions>()
                    .Bind(section)
                    .Validate(option => !option.IsEnabled || !string.IsNullOrWhiteSpace(option.PolicyName), "CorsOptions:PolicyName is required when CORS is enabled.")
                    .Validate(option => !option.IsEnabled || option.IsAllCors || option.Origins.Length > 0, "CorsOptions:Origins must be configured when CORS is enabled and IsAllCors is false.")
                    .ValidateOnStart();

                var option = section.Get<CorsOptions>() ?? new CorsOptions();
                if (option.IsEnabled)
                {
                    string policyName = option.PolicyName;
                    services.AddCors(options =>
                    {
                        options.AddPolicy(policyName, builder =>
                        {
                            if (option.IsAllCors)
                            {
                                builder.AllowAnyOrigin();
                            }
                            else
                            {
                                builder.WithOrigins(option.Origins);
                            }

                            builder
                                .AllowAnyMethod()
                                //.AllowCredentials()
                                .AllowAnyHeader()
                                .SetPreflightMaxAge(TimeSpan.FromSeconds(1728000));
                        });
                    });
                }
            }

            public IServiceCollection AddHealthChecks(IConfiguration configuration)
            {
                var hcBuilder = services.AddHealthChecks();
                hcBuilder.AddCheck(
                    "self",
                    () => HealthCheckResult.Healthy(),
                    tags: ["live"]);
                var connection = configuration.GetConnectionString("ActivationConnection") ?? string.Empty;
                hcBuilder.AddDbConnectionCheck("postgresql", _ => new NpgsqlConnection(connection));
                return services;
            }

            public IServiceCollection AddApplicationCaching(IConfiguration configuration)
            {
                ArgumentNullException.ThrowIfNull(configuration);
                var section = configuration.GetSection(CachingOptions.SectionName);
                var backend = section["Backend"] ?? "Memory";
                if (!section.GetValue(nameof(CachingOptions.Enabled), true)
                    || string.Equals(backend, "Memory", StringComparison.OrdinalIgnoreCase))
                {
                    return services.AddGovernedCaching(options => section.Bind(options));
                }

                if (!string.Equals(backend, "Redis", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Caching:Backend must be Memory or Redis.");
                }

                var connection = configuration.GetConnectionString("CacheRedis");
                if (string.IsNullOrWhiteSpace(connection))
                {
                    throw new InvalidOperationException("ConnectionStrings:CacheRedis is required when Caching:Backend is Redis.");
                }

                return services.AddGovernedRedisCaching(redis =>
                {
                    redis.Configuration = connection;
                    redis.InstanceName = section["Redis:InstanceName"] ?? "MS.Microservice.Lab:";
                }, options => section.Bind(options));
            }
            public IServiceCollection AddApplicationInfrastructure(IConfiguration configuration)
            {
                services.AddMicroserviceEfCorePersistence(configuration);
                services.AddMicroserviceSqlSugarPersistence(configuration);
                var eventStore = configuration.GetConnectionString("EventStoreConnection");
                if (string.IsNullOrWhiteSpace(eventStore))
                {
                    throw new InvalidOperationException("ConnectionStrings:EventStoreConnection is required.");
                }

                services.AddPostgresEventSourcing(eventStore);
                services.AddMsOpenTelemetry(configuration);
                services.AddScoped<IOrderWorkflowAppService, OrderWorkflowAppService>();
                services.AddScoped<IOrderQueryAppService, OrderQueryAppService>();

                return services;
            }

            public IServiceCollection AddCustomConfiguration(IConfiguration configuration)
            {
                services.AddOptions();
                services.AddSingleton(TimeProvider.System);
                services.AddOptions<LabTokenIssuerOptions>()
                    .Bind(configuration.GetSection(LabTokenIssuerOptions.SectionName))
                    .PostConfigure(options => options.Validate())
                    .ValidateOnStart();

                services.AddOptions<IdentityOptions>()
                    .Bind(configuration.GetSection(IdentityOptions.Name))
                    .PostConfigure(options => options.JwtBearerOption = LabTokenIssuerOptions.ValidationOptions(configuration))
                    .ValidateOnStart();

                services.AddOptions<SampleUploadOptions>()
                    .Bind(configuration.GetSection(SampleUploadOptions.SectionName))
                    .Validate(
                        options => options.MaxImageBytes is > 0 and <= SampleUploadOptions.MaximumConfiguredFileBytes,
                        $"SampleUploadOptions:MaxImageBytes must be between 1 and {SampleUploadOptions.MaximumConfiguredFileBytes} bytes.")
                    .Validate(
                        options => options.MaxExcelBytes is > 0 and <= SampleUploadOptions.MaximumConfiguredFileBytes,
                        $"SampleUploadOptions:MaxExcelBytes must be between 1 and {SampleUploadOptions.MaximumConfiguredFileBytes} bytes.")
                    .Validate(
                        options => SampleUploadOptions.IsSafeStorageDirectory(options.StorageDirectory),
                        "SampleUploadOptions:StorageDirectory must be a safe relative path below the content root.")
                    .ValidateOnStart();

                return services;
            }

            public IServiceCollection AddCustomSwagger(IConfiguration configuration)
            {
                services.AddPlatformSwagger(options =>
                {
                    configuration.GetSection(SwaggerOptions.SectionName).Bind(options);
                });
                return services;
            }

            public IServiceCollection AddCustomAuthentication(IConfiguration configuration)
            {
                var validation = LabTokenIssuerOptions.ValidationOptions(configuration);
                if (configuration.GetValue<bool>("LabAuthorization:CacheRolePermissions"))
                {
                    services.AddSingleton<RolePermissionCache>();
                    services.AddScoped<IUserPermissionReader>(provider =>
                    {
                        var db = provider.GetRequiredService<ActivationDbContext>();
                        var endpoint = provider.GetService<IHttpContextAccessor>()?.HttpContext?.GetEndpoint();
                        // 仅要求登录的接口不加载角色。临时发起的授权仍可走数据库单项查询。
                        if (endpoint is not null && !endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                            .Any(data => !string.IsNullOrEmpty(data.Policy)))
                        {
                            return new UserPermissionReader(db);
                        }

                        return new UserPermissionReader(db, provider.GetRequiredService<RolePermissionCache>());
                    });
                }
                else
                {
                    services.AddScoped<IUserPermissionReader, UserPermissionReader>();
                }
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options =>
                    {
                        options.SaveToken = false;
                        options.MapInboundClaims = false;

                        options.TokenValidationParameters = new TokenValidationParameters()
                        {
                            ValidateIssuerSigningKey = true,
                            ValidateAudience = true,
                            ValidAudiences = validation.Audiences,
                            IgnoreTrailingSlashWhenValidatingAudience = false,
                            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                            ValidateLifetime = true,
                            ValidateIssuer = true,
                            ValidIssuers = validation.Issuers,
                            ClockSkew = System.TimeSpan.Zero,
                            RequireExpirationTime = true,
                            NameClaimType = JwtClaimTypes.NickName,
                            RoleClaimType = JwtClaimTypes.Role,
                        };
                        options.TokenValidationParameters.IssuerSigningKeys = validation.SecurityKeys!
                            .Select(key => new SymmetricSecurityKey(Encoding.ASCII.GetBytes(key))).ToArray();
                        options.Events.OnTokenValidated = ValidateAccountAsync;
                    });
                services.AddAuthorization(option =>
                {
                    // 只保护已匹配的端点。未知路径交还路由处理，保留 404。
                    option.FallbackPolicy = new AuthorizationPolicyBuilder()
                        .RequireAssertion(context => context.Resource is HttpContext http && http.GetEndpoint() is null
                            || context.User.Identity?.IsAuthenticated == true)
                        .Build();
                    foreach (var permission in LabPermissions.Registered)
                    {
                        var policyName = permission == LabPermissions.MessagingOperations ? "LabMessagingOperations" : permission;
                        option.AddPolicy(policyName, policy => policy.RequireAuthenticatedUser()
                            .AddRequirements(new RbacRequirement(permission)));
                    }
                });

                services.AddScoped<IAuthorizationHandler>(provider =>
                    new RbacAuthorizationHandler(provider.GetRequiredService<IUserPermissionReader>()));

                return services;
            }

            private static async Task ValidateAccountAsync(TokenValidatedContext context)
            {
                if (context.Principal is not { } principal || !LabClaims.TryGetUserId(principal, out var id) ||
                    !LabClaims.TryBindSubject(principal, id) || !LabClaims.TryGetTokenVersion(principal, out var version))
                {
                    context.Fail("Invalid Lab subject.");
                    return;
                }

                var reader = context.HttpContext.RequestServices.GetRequiredService<IUserPermissionReader>();
                if (!await reader.IsSessionActiveAsync(id, version, context.HttpContext.RequestAborted))
                {
                    context.Fail("Inactive Lab account.");
                }
            }
        }
    }
}
