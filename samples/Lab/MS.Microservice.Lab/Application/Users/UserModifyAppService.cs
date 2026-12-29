using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Infrastructure.Applications.Users;

namespace MS.Microservice.Lab.Application.Users
{
    public class UserModifyAppService(
        IUserDomainService userDomainService,
        CurrentUserResolver currentUserResolver,
        IUserPasswordService userPasswordService) : IUserModifyAppService
    {
        public async Task<Either<Error, bool>> ModifyAsync(UserModifyCommand request, CancellationToken cancellationToken = default)
        {
            var current = await currentUserResolver.CurrentUserEitherAsync(cancellationToken);
            if (current.IsLeft)
            {
                return F.Left(current.Left);
            }

            var input = new UserModifyState(request, current.Right, [], null);
            return await input.ValidateAsync(cancellationToken)
                .BindAsync(state => EitherExtensions.TryAsync(async () => state with
                {
                    ExistingUser = await userDomainService.FindWithRolesAsync(request.Account, cancellationToken)
                }, code: "user.modify.load"))
                .Bind(state => state.EnsureExistingUserEither())
                .BindAsync(state => AuthorizeAndLoadRolesAsync(state, cancellationToken))
                .Bind(state => state.ToExecutionEither(userPasswordService))
                .BindAsync(execution => PersistAsync(execution, cancellationToken));
        }

        private async Task<Either<Error, UserModifyReadyState>> AuthorizeAndLoadRolesAsync(
            UserModifyReadyState state, CancellationToken cancellationToken)
        {
            if (state.CurrentUser.Id != state.ExistingUser.Id && !string.IsNullOrEmpty(state.Command.Passowrd) &&
                !await currentUserResolver.HasPermissionAsync(LabPermissions.ResetPassword))
            {
                return F.Left(UserWriteAccess.Forbidden);
            }

            return await UserWriteAccess.ResolveRolesAsync(currentUserResolver, userDomainService,
                    state.CurrentUser.Id, state.ExistingUser, state.Command.Roles, cancellationToken)
                .Map(roles => state with { AvailableRoles = roles });
        }

        private async Task<Either<Error, bool>> PersistAsync(UserModifyExecution execution, CancellationToken cancellationToken)
            => await EitherExtensions.TryAsync(() => userDomainService.UpdateLoadedUserAsync(execution.ExistingUser!, execution.User, cancellationToken), code: "user.modify.update")
                .Where(
                    predicate: updated => updated,
                    leftFactory: _ => Error.Unexpected("用户修改失败", ["UpdateLoadedUserAsync returned false."]));

    }
}
