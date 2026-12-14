# ASP.NET Core host components

Provides HTTP error handling, trace IDs, proxy/CORS configuration, optional rate limits, request deadlines, health checks, external JWT validation and upload screening.

| Capability | Entry point | Reference |
| --- | --- | --- |
| HTTP defaults | `AddPlatformHttp` / `UsePlatformHttp` | ProblemDetails and trace-correlated errors |
| URL segment versioning | `AddPlatformApiVersioning` | [Route templates, MVC conventions and Swagger groups](docs/api-versioning.md) |
| Rate limits | `AddPlatformRateLimiting` / `UsePlatformRateLimiting` | [Policies and limits](docs/rate-limiting.md) |
| Request deadlines | `AddPlatformRequestTimeouts` / `UsePlatformRequestTimeouts` | [Cancellation behavior](docs/request-timeouts.md) |
| Health checks | `AddPlatformHealthChecks` / `MapPlatformHealthChecks` | [Liveness and readiness](docs/health-checks.md) |
| Database readiness | `AddDbConnectionCheck` | [Connection probe](docs/db-health-checks.md) |
| Application errors | `ApplicationErrorResults.ToProblem` | [Error-code mapping](docs/application-errors.md) |
| Request validation | .NET 10 generated validation | [Binding limitations](docs/minimal-api-validation.md) |
| Upload screening | `FileUploadValidator` | [Implementation and tests](docs/uploads.md) |
| External identity | `AddExternalJwtIdentity` / `RequireExternalScope` | [Permission semantics](docs/permission-check-design.md) |
| Automatic audit operations | `AddAutomaticAuditOperations` | Trusted identity and `[AuditOperation]` actions; see below |

## URL segment versioning

Set `Http:ApiVersioning:Enabled` to `true` in Reference or Lab to select versions from the URL. Clients keep using paths such as `/api/v1/profiles`. Lab serves the v1 OpenAPI document at `/swagger/v1/swagger.json`. The switch defaults to `false`.

In a custom host, register versioning before building the app and declare each business route's supported versions.

```csharp
builder.Services.AddPlatformApiVersioning();
var app = builder.Build();
var v1 = app.NewVersionedApi().MapGroup("/api/v{version:apiVersion}").HasApiVersion(1, 0);
v1.MapGet("/catalog", () => new[] { "book" });
```

## Host setup

```csharp
using MS.Microservice.AspNetCore;
using MS.Microservice.AspNetCore.Uploads;

var builder = ServiceHost.CreateBuilder(args);
builder.Services.AddPlatformHttp(builder.Configuration);
builder.Services.AddScoped<FileUploadValidator>();
builder.Services.AddControllers();
var app = builder.Build();
app.UsePlatformHttp();
app.MapControllers();
app.Run();
```

| Configuration | Meaning |
| --- | --- |
| Application settings | Loaded from the deployed application directory |
| `Http:KnownProxies` | Explicit trusted proxy IP addresses |
| `Cors:Origins` | Origin allowlist; an empty list does not grant cross-origin access |
| Optional policies | Hosts supply rate-limit and timeout policies, then enable their middleware |

Unhandled 500 responses hide internal details. Default exception logs contain metadata rather than request bodies or exception messages. Readiness probes use the `ready` tag; explicitly allow anonymous access only to endpoints intended to be public. If shutdown begins during a probe, the endpoint returns 503 before the custom readiness writer runs. [Shutdown during readiness checks](docs/health-checks.md#探针执行期间收到停机信号)

## External JWT validation

Configure `Authentication:Authority` and `Authentication:Audience`, then register and enable authentication before protected endpoints:

```csharp
var identity = builder.Configuration.GetSection("Authentication").Get<ExternalIdentityOptions>() ?? new();
builder.Services.AddExternalJwtIdentity(identity, builder.Environment);
var reports = new AuthorizationPolicyBuilder().RequireExternalScope(identity, "reports.read").Build();
builder.Services.AddAuthorization(options => options.AddPolicy("Reports", reports));
// After app.UsePlatformHttp():
app.UseAuthentication();
app.UseAuthorization();
```

| Parameter / policy | Default or requirement |
| --- | --- |
| `Authority`, `Audience` | Required; production Authority uses HTTPS |
| `SubjectClaimType` | `sub`; exactly one distinct, non-empty subject is required |
| `RoleClaimType` | `roles` |
| `PermissionClaimType` | `scope`; required only when building a scope policy |
| Permission matching | Ordinal and case-sensitive; claims can contain space-separated scopes |

Use `Microsoft.AspNetCore.Authorization` for the policy builder. Configure the identity before registration; the same `ExternalIdentityOptions` instance is available from DI for host identity mapping. `AddExternalJwtIdentity` validates Authority, Audience and subject/role mappings without requiring any permission settings or registering named application policies. `RequireExternalScope` validates its subject mapping, permission claim mapping and explicit permission when the policy is built. It includes authentication and subject requirements because named policies do not inherit the default policy.

The component validates external tokens and does not issue tokens or store passwords. Its fallback policy protects endpoints unless they explicitly allow anonymous access. Development may use an HTTP identity provider. [Reference](../../../samples/Reference/MS.Microservice.Reference.Web/README.md) registers its own profile and message-operation policies with the generic scope helper.

### Compatibility registration

`AddExternalIdentity(configuration, environment)` remains available with its original signature and behavior. It binds the `Authentication` section, performs the full `ExternalIdentityOptions.Validate(bool)` check, and registers `Manage` and `MessagingOperations`. Their defaults remain `ManagePermission=profiles.manage` and `OperationsPermission=messaging.manage`, with `PermissionClaimType=scope`. These policies retain their existing reads of the registered mutable options. The generic JWT entry point ignores the two compatibility permission properties, including empty values; the existing options properties and defaults remain available for callers and Reference configuration.

## Upload validation

Use this action in a host configured with MVC and authentication as above:

```csharp
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MS.Microservice.AspNetCore.Uploads;

[ApiController, Route("uploads"), Authorize]
public sealed class UploadsController(FileUploadValidator validator) : ControllerBase
{
    [HttpPost("image"), RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> ValidateImage(IFormFile file, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(file, UploadFileKind.Image,
            maximumBytes: 5 * 1024 * 1024, cancellationToken: cancellationToken);
        if (!result.IsValid) return StatusCode(result.StatusCode, result.Message);
        return Ok(new { result.Extension });
    }
}
```

| Input / result | Rule |
| --- | --- |
| `kind` | `Image` or `Excel` |
| `maximumBytes` | Host-selected positive per-file limit; the exact boundary is allowed |
| Missing / empty / oversized | 400 / 400 / 413 |
| Type or signature mismatch | 415 |
| Success | 200, empty message and lowercase extension |
| Stream | Validator disposes the stream it opens; reopen the file for later processing |

| Kind | Extension | Content-Type |
| --- | --- | --- |
| Image | `.jpg`, `.jpeg` | `image/jpeg` |
| Image | `.png` | `image/png` |
| Image | `.webp` | `image/webp` |
| Excel | `.xls` | `application/vnd.ms-excel` |
| Excel | `.xlsx` | `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` |

Extension and MIME comparisons ignore case and must agree. This is a header check, not complete image/workbook validation: an ordinary ZIP can pass the XLSX signature. Later processors must decode or parse the content. The size check trusts `IFormFile.Length`; request-body limits must separately allow multipart overhead while bounding the whole request. The host owns authorization, storage paths, file names and retention. Cancellation and I/O errors propagate.

The separate [MVC encryption adapter](../MS.Microservice.AspNetCore.Encryption/README.md) handles explicitly registered request envelopes and is an optional dependency.

## Automatic audit operations

Supply trusted scope/actor identifiers from the host's authentication, then tag MVC actions or controllers:

```csharp
using System.Security.Claims;
using MS.Microservice.AspNetCore.Auditing;
using MS.Microservice.Core.Auditing;

builder.Services.AddControllers().AddAutomaticAuditOperations(options =>
{
    options.ResolveIdentity = http =>
    {
        var actor = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var tenant = http.User.FindFirstValue("tenant_id");
        return actor is null || tenant is null ? null : new AuditHttpIdentity(tenant, actor);
    };
});

// On an authenticated MVC action:
// [AuditOperation("order.approve")]
```

The filter opens one scoped operation around a tagged action, supplies a trace correlation ID and disposes the scope on completion. Untagged actions do not create an operation; a null identity returns 403 before invoking a tagged action. The host still applies authorization, validates the claims and chooses tenant/actor semantics. Do not resolve identity from an untrusted request parameter.

This adapter supplies operation identity, not entity interception. Pair it with [AuditedDbContext and field declarations](../../../MS.Microservice.Persistence/src/MS.Microservice.Persistence.EFCore/README.md#automatic-business-auditing). It does not inspect request/result bodies or intercept arbitrary service methods. Background jobs and non-MVC endpoints begin an `AuditOperationContext` explicitly. Register it as scoped when using only the persistence component.
