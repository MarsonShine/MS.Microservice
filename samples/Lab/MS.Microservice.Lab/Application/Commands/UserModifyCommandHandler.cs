using MS.Microservice.Lab.Application.Validations;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Core.Extension;
using MS.Microservice.Lab.Application.Identity;
using Wolverine;

namespace MS.Microservice.Lab.Application.Commands
{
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

            if (request.Roles.Count > 0)
            {
                var roles = await _userDomainService.GetAllRolesAsync(cancellationToken);
                var roleIds = roles.Select(r => r.Id).ToHashSet();
                foreach (var r in request.Roles)
                {
                    if (roleIds.Contains(r.Id) == false)
                    {
                        return (false, "错误的角色参数");
                    }
                }
            }
            var exitUser = await _userDomainService.FindAsync(request.Account, cancellationToken);
            if (exitUser == null)
            {
                //考虑自动创建账号
                //如果创建参数要全传
                return (false, ExceptionConsts.UserNotExisted);
            }

            var user = new Domain.Aggregates.IdentityModel.User(request.Account, string.Empty, string.Empty, false, request.Telephone, currentUser.Id, currentUser.Id, request.Email, request.UserName, "", "");
            if (request.Passowrd.IsNotNullOrEmpty())
            {
                user.SetPasswordHash(_userPasswordService.HashPassword(user, request.Passowrd));
            }
            if (request.Roles?.Count > 0)
            {
                user.Roles.AddIfNotContains(
                   request.Roles.Select(r => new Domain.Aggregates.IdentityModel.Role(r.Id, r.Name!, ""))
               );
            }


            var updated = await _userDomainService.UpdateUserAsync(user, cancellationToken);
            return updated ? (true, null) : (false, "用户修改失败");
        }
    }
}
