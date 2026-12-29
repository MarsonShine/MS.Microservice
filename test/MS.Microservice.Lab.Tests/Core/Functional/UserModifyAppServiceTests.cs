using MS.Microservice.Core.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using NSubstitute;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading;
using Xunit;

namespace MS.Microservice.Core.Tests.Functional
{
    public class UserModifyAppServiceTests
    {
        private sealed class PersistedUser : User
        {
            public PersistedUser(int id)
                : base(
                    account: "demo-account",
                    password: "old-password",
                    salt: "salt-value",
                    isDisabled: false,
                    telephone: "13800138000",
                    creatorId: 1,
                    updatorId: 1,
                    email: "demo@example.com",
                    name: "原用户",
                    fzAccount: string.Empty,
                    fzId: string.Empty)
            {
                Id = id;
            }
        }

        [Fact]
        public async Task ModifyAsync_WhenPipelineIsValid_ReturnsSuccess()
        {
            var userDomainService = Substitute.For<IUserDomainService>();
            var userPasswordService = Substitute.For<IUserPasswordService>();
            userPasswordService
                .HashPassword(Arg.Any<User>(), "Password123")
                .Returns("versioned-password-hash");

            userDomainService.FindFzAccountAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns((User?)null);
            userDomainService.GetRolesForAssignmentAsync(Arg.Any<int[]>(), Arg.Any<CancellationToken>())
                .Returns([new RoleForAssignment(new Role(1, "Admin", "管理员"), false)]);

            var existingUser = new PersistedUser(11);

            userDomainService.FindWithRolesAsync("demo-account", Arg.Any<CancellationToken>())
                .Returns(existingUser);
            userDomainService.UpdateLoadedUserAsync(existingUser, Arg.Any<User>(), Arg.Any<CancellationToken>())
                .Returns(true);

            var httpContext = new DefaultHttpContext();
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(JwtClaimTypes.Id, "7"),
                new Claim(JwtClaimTypes.NickName, "creator"),
                new Claim(JwtClaimTypes.PhoneNumber, "13800138000")
            ], "test"));

            var accessor = Substitute.For<IHttpContextAccessor>();
            accessor.HttpContext.Returns(httpContext);

            var currentUserResolver = RoleAssignmentTests.CreateResolver(accessor);
            var service = new UserModifyAppService(userDomainService, currentUserResolver, userPasswordService);

            var result = await service.ModifyAsync(CreateCommand([new RoleDto { Id = 1, Name = "Admin" }]));

            Assert.True(result.IsRight);
            Assert.True(result.Right);
            await userDomainService.Received(1).UpdateLoadedUserAsync(existingUser,
                Arg.Is<User>(user =>
                    user.Account == "demo-account"
                    && user.Salt == User.ModernPasswordSaltMarker
                    && user.CreatorId == 7
                    && user.UpdaterId == 7
                    && user.Password == "versioned-password-hash"
                    && user.Roles.Count == 1
                    && user.Roles.Single().Id == 1),
                Arg.Any<CancellationToken>());
        }

        [Fact]
        public void ToExecutionEither_WhenPasswordIsEmpty_DoesNotReplacePassword()
        {
            var userPasswordService = Substitute.For<IUserPasswordService>();
            var state = new UserModifyReadyState(
                CreateCommand(rawPassword: string.Empty),
                new CurrentUser(7, "creator", "creator@example.com", "13800138000", []),
                [],
                new PersistedUser(11));

            var result = state.ToExecutionEither(userPasswordService);

            Assert.True(result.IsRight);
            Assert.Equal(string.Empty, result.Right.User.Password);
            Assert.Equal(string.Empty, result.Right.User.Salt);
            userPasswordService.DidNotReceiveWithAnyArgs().HashPassword(default!, default!);
        }

        private static UserModifyCommand CreateCommand(List<RoleDto>? roles = null, string rawPassword = "Password123")
        {
            var encodedPassword = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawPassword));

            return new UserModifyCommand(
                account: "demo-account",
                userName: "示例用户",
                passowrd: encodedPassword,
                telephone: "13800138000",
                email: "demo@example.com",
                roles: roles ?? []);
        }
    }
}
