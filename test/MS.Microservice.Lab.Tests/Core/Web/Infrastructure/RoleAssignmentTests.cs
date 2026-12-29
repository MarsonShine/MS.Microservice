using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using MS.Microservice.Core.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using NSubstitute;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public sealed class RoleAssignmentTests
{
    internal static CurrentUserResolver CreateResolver(IHttpContextAccessor accessor, bool allowed = true)
    {
        var authorization = Substitute.For<IAuthorizationService>();
        var context = accessor.HttpContext!;
        authorization.AuthorizeAsync(context.User, context, LabPermissions.AssignRoles)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        authorization.AuthorizeAsync(context.User, context, LabPermissions.ResetPassword)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        return new CurrentUserResolver(accessor, authorization);
    }

    private static CurrentUserResolver Editor()
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtClaimTypes.Id, "7")], "test"))
        });
        return CreateResolver(accessor, false);
    }

    [Fact]
    public async Task CreationWithRolesRequiresAssignmentPermissionBeforeHashingOrSaving()
    {
        var users = Substitute.For<IUserDomainService>();
        var passwords = Substitute.For<IUserPasswordService>();
        var service = new UserCreateAppService(users, Editor(), passwords);
        var request = new UserCreatedCommand("demo", "User", Convert.ToBase64String(Encoding.UTF8.GetBytes("Password123")),
            "13800138000", "user@example.org", [new RoleDto { Id = 1 }]);

        var result = await service.CreateAsync(request);

        Assert.Equal("forbidden", result.Left.Code);
        passwords.DidNotReceiveWithAnyArgs().HashPassword(default!, default!);
        await users.DidNotReceiveWithAnyArgs().CreateUserEitherAsync(default!, default);
    }

    [Fact]
    public async Task CancelingTheRoleQueryDuringUpdateDoesNotWrite()
    {
        var users = Substitute.For<IUserDomainService>();
        var existing = new User("target", "", "", false, "", 1, 1, "", "", "", "") { Id = 20 };
        existing.AddRole(new Role(1, "member", ""));
        users.FindWithRolesAsync("target", Arg.Any<CancellationToken>()).Returns(existing);
        using var cts = new CancellationTokenSource();
        users.GetRolesForAssignmentAsync(Arg.Any<int[]>(), cts.Token).Returns(_ =>
        {
            cts.Cancel();
            return Task.FromCanceled<List<RoleForAssignment>>(cts.Token);
        });
        var command = new UserModifyCommand("target", "User", "", "", "", [new RoleDto { Id = 1 }]);
        var service = new UserModifyAppService(users, Editor(), Substitute.For<IUserPasswordService>());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ModifyAsync(command, cts.Token));
        await users.DidNotReceiveWithAnyArgs().UpdateLoadedUserAsync(default!, default!, default);
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 99, false)]
    [InlineData(1, 1, true)]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, false, true)]
    public async Task BothUpdatePathsCheckActualRoleChanges(int previous, int next, bool allowed, bool resetPassword = false)
    {
        var users = Substitute.For<IUserDomainService>();
        var passwords = Substitute.For<IUserPasswordService>();
        var existing = new User("demo", "", "", false, "", 1, 1, "", "", "", "") { Id = 20 };
        if (previous > 0)
        {
            existing.AddRole(new Role(previous, "original", ""));
        }
        users.FindWithRolesAsync("demo", Arg.Any<CancellationToken>()).Returns(existing);
        users.GetRolesForAssignmentAsync(Arg.Any<int[]>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<int[]>().Select(id => new RoleForAssignment(new Role(id, "member", ""), false)).ToList());
        users.UpdateLoadedUserAsync(existing, Arg.Any<User>(), Arg.Any<CancellationToken>()).Returns(true);
        var command = new UserModifyCommand("demo", "User", resetPassword ? Convert.ToBase64String("Password123"u8) : "", "", "", next > 0 ? [new RoleDto { Id = next }] : []);
        var editor = Editor();

        var result = await new UserModifyAppService(users, editor, passwords).ModifyAsync(command);
        var (success, message) = await new UserModifyCommandHandler(users, editor, passwords).Handle(command, default);

        Assert.Equal(allowed, success);
        Assert.Equal(allowed, result.IsRight);
        if (!allowed)
        {
            await users.DidNotReceiveWithAnyArgs().GetRolesForAssignmentAsync(default!, default);
            Assert.Equal("forbidden", message);
            Assert.Equal("forbidden", result.Left.Code);
        }
        await users.Received(allowed ? 2 : 0).UpdateLoadedUserAsync(existing, Arg.Any<User>(), Arg.Any<CancellationToken>());
    }
}
