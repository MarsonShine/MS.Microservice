using Microsoft.AspNetCore.Authorization;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Infrastructure.Authorizations.Requirements;

namespace MS.Microservice.Lab.Infrastructure.Authorizations.Handlers;

public class RbacAuthorizationHandler : AuthorizationHandler<RbacRequirement>
{
    private readonly IUserPermissionReader _permissions;

    public RbacAuthorizationHandler(IUserDomainService userDomainService)
        : this(new UserServicePermissionReader(userDomainService))
    {
    }

    internal RbacAuthorizationHandler(IUserPermissionReader permissions)
    {
        _permissions = permissions;
    }

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, RbacRequirement requirement)
    {
        if (context.Resource is not HttpContext http ||
            !LabClaims.TryGetUserId(context.User, out var userId) ||
            !LabClaims.TryGetClaimedRoleIds(context.User, requirement.ClaimType, out var roleIds) ||
            GetPermission(http, requirement) is not { } permission ||
            !await _permissions.HasPermissionAsync(userId, [.. roleIds], permission, http.RequestAborted))
        {
            context.Fail();
            return;
        }

        context.Succeed(requirement);
    }

    private static string? GetPermission(HttpContext http, RbacRequirement requirement)
    {
        if (!string.IsNullOrWhiteSpace(requirement.Path))
        {
            return LabPermissions.GetCode(requirement.Path);
        }

        var values = http.Request.RouteValues;
        var controller = values["controller"]?.ToString();
        var action = values["action"]?.ToString();
        return string.IsNullOrWhiteSpace(controller) || string.IsNullOrWhiteSpace(action)
            ? null
            : LabPermissions.GetCode($"{controller}/{action}");
    }
}
