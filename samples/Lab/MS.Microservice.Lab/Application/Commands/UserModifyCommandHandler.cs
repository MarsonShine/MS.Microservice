using MS.Microservice.Lab.Application.Validations;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using Wolverine.Attributes;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Core.Extension;
using MS.Microservice.Lab.Application.Identity;

namespace MS.Microservice.Lab.Application.Commands
{
    public sealed record UserModifyResult(bool Success, string? Message);

    public class UserModifyCommandHandler
    {
        private readonly IUserDomainService _userDomainService;
        private readonly CurrentUserResolver _currentUserResolver;
        private readonly IUserPasswordService _userPasswordService;
        public UserModifyCommandHandler(
            IUserDomainService userDomainService,
            CurrentUserResolver currentUserResolver,
            IUserPasswordService userPasswordService)
        {
            _userDomainService = userDomainService;
            _currentUserResolver = currentUserResolver;
            _userPasswordService = userPasswordService;
        }

        // Wolverine 会把元组拆成多条消息。向控制器返回单个结果，避免保存成功后仍收到默认值。
        public static async Task<UserModifyResult> HandleAsync(
            UserModifyCommand request, UserModifyCommandHandler handler, CancellationToken cancellationToken)
        {
            var (success, message) = await handler.Handle(request, cancellationToken);
            return new UserModifyResult(success, message);
        }

        [WolverineIgnore]
        public async Task<(bool, string?)> Handle(UserModifyCommand request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentUser = await _currentUserResolver.CurrentUserAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (currentUser is null)
            {
                throw new ArgumentException(nameof(CurrentUserResolver));
            }

            var validator = new UserModifyCommandValidator();
            var result = await validator.ValidateAsync(request, cancellationToken);
            if (!result.IsValid)
            {
                return (false, result.ToString());
            }

            var existingUser = await _userDomainService.FindAsync(request.Account, cancellationToken);
            if (existingUser == null)
            {
                return (false, ExceptionConsts.UserNotExisted);
            }

            if (!await UserWriteAccess.CanModifyAsync(_currentUserResolver, _userDomainService, currentUser.Id, existingUser, request, cancellationToken))
            {
                return (false, UserWriteAccess.Forbidden.Code);
            }

            List<Domain.Aggregates.IdentityModel.Role> roles = [];
            if (request.Roles.Count > 0)
            {
                roles = await _userDomainService.GetAllRolesAsync(cancellationToken);
                var roleIds = roles.Select(r => r.Id).ToHashSet();
                foreach (var r in request.Roles)
                {
                    if (roleIds.Contains(r.Id) == false)
                    {
                        return (false, "错误的角色参数");
                    }
                }
            }

            var user = new Domain.Aggregates.IdentityModel.User(request.Account, string.Empty, string.Empty, false, request.Telephone, currentUser.Id, currentUser.Id, request.Email, request.UserName, "", "");
            if (request.Passowrd.IsNotNullOrEmpty())
            {
                user.SetPasswordHash(_userPasswordService.HashPassword(user, request.Passowrd));
            }
            if (request.Roles.Count > 0)
            {
                user.Roles.AddIfNotContains(
                    roles.Where(role => request.Roles.Any(requested => requested.Id == role.Id)));
            }

            var updated = await _userDomainService.UpdateLoadedUserAsync(existingUser, user, cancellationToken);
            return updated ? (true, null) : (false, "用户修改失败");
        }
    }
}
