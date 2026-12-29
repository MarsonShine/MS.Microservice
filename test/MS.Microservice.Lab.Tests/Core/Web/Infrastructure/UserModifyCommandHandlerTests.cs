using Microsoft.AspNetCore.Http;
using MS.Microservice.Core.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using NSubstitute;
using System.Security.Claims;
using System.Text;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public class UserModifyCommandHandlerTests
{
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "用户修改失败")]
    public async Task Handle_WhenPasswordIsProvided_SubmitsVersionedHashAndReportsSaveResult(bool saved, string? message)
    {
        var userDomainService = Substitute.For<IUserDomainService>();
        var userPasswordService = Substitute.For<IUserPasswordService>();
        userPasswordService
            .HashPassword(Arg.Any<User>(), "Password123")
            .Returns("versioned-password-hash");
        userDomainService
            .FindFzAccountAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(null));
        userDomainService
            .GetRolesForAssignmentAsync(Arg.Any<int[]>(), Arg.Any<CancellationToken>())
            .Returns([new RoleForAssignment(new Role(1, "Admin", "Administrator"), false)]);
        var existingUser = new PersistedUser(11);
        userDomainService
            .FindWithRolesAsync("demo-account", Arg.Any<CancellationToken>())
            .Returns(existingUser);
        userDomainService
            .UpdateLoadedUserAsync(existingUser, Arg.Any<User>(), Arg.Any<CancellationToken>())
            .Returns(saved);

        var currentUserResolver = CreateCurrentUserResolver(userDomainService);
        var handler = new UserModifyCommandHandler(
            userDomainService,
            currentUserResolver,
            userPasswordService);

        using var cancellation = new CancellationTokenSource();
        var result = await handler.Handle(CreateCommand(), cancellation.Token);

        Assert.Equal(saved, result.Item1);
        Assert.Equal(message, result.Item2);
        await userDomainService.DidNotReceiveWithAnyArgs().FindFzAccountAsync(default!, default);
        await userDomainService.Received(1).UpdateLoadedUserAsync(existingUser,
            Arg.Is<User>(user =>
                user.Password == "versioned-password-hash"
                && user.Salt == User.ModernPasswordSaltMarker
                && user.HasModernPasswordHash()),
            Arg.Any<CancellationToken>());
    }

    private static CurrentUserResolver CreateCurrentUserResolver(IUserDomainService userDomainService)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(JwtClaimTypes.Id, "7"),
                new Claim(JwtClaimTypes.NickName, "creator"),
                new Claim(JwtClaimTypes.PhoneNumber, "13800138000")
            ], "test"))
        };
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);
        return RoleAssignmentTests.CreateResolver(accessor);
    }

    private static UserModifyCommand CreateCommand()
    {
        var encodedPassword = Convert.ToBase64String(Encoding.UTF8.GetBytes("Password123"));
        return new UserModifyCommand(
            "demo-account",
            "Demo User",
            encodedPassword,
            "13800138000",
            "demo@example.com",
            [new RoleDto { Id = 1, Name = "Admin" }]);
    }

    private sealed class PersistedUser : User
    {
        public PersistedUser(int id)
            : base(
                "demo-account",
                "legacy-password-hash",
                "a1b2",
                false,
                "13800138000",
                1,
                1,
                "demo@example.com",
                "Demo User",
                string.Empty,
                string.Empty)
        {
            Id = id;
        }
    }
}
