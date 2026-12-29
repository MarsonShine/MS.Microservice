using System.Diagnostics.CodeAnalysis;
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
            !TryGetPermissionPath(http, requirement, out var permission) ||
            !await _permissions.HasPermissionAsync(userId, [.. roleIds], permission, http.RequestAborted))
        {
            context.Fail();
            return;
        }

        context.Succeed(requirement);
    }

    private static bool TryGetPermissionPath(
        HttpContext httpContext,
        RbacRequirement requirement,
        [NotNullWhen(true)] out string? permissionPath)
    {
        if (!string.IsNullOrWhiteSpace(requirement.Path))
        {
            permissionPath = LabPermissions.Normalize(requirement.Path);
            return permissionPath.Length > 0;
        }

        var routeValues = httpContext.Request.RouteValues;
        var controller = routeValues["controller"]?.ToString();
        var action = routeValues["action"]?.ToString();
        if (string.IsNullOrWhiteSpace(controller) || string.IsNullOrWhiteSpace(action))
        {
            permissionPath = null;
            return false;
        }

        permissionPath = LabPermissions.Normalize($"{controller}/{action}");
        return true;
    }
}
