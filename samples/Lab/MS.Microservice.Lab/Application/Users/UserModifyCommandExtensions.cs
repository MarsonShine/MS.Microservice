using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Validations;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using User = MS.Microservice.Domain.Aggregates.IdentityModel.User;

namespace MS.Microservice.Lab.Application.Users
{
    public sealed record UserModifyState(
        UserModifyCommand Command,
        CurrentUser CurrentUser,
        IReadOnlyCollection<Role> AvailableRoles,
        User? ExistingUser);

    public sealed record UserModifyReadyState(
        UserModifyCommand Command,
        CurrentUser CurrentUser,
        IReadOnlyCollection<Role> AvailableRoles,
        User ExistingUser);

    public sealed record UserModifyExecution(User User);

    public static class UserModifyCommandExtensions
    {
        extension(UserModifyState state)
        {
            public async Task<Either<Error, UserModifyState>> ValidateAsync(CancellationToken cancellationToken = default)
            {
                var validator = new UserModifyCommandValidator();
                var validationResult = await validator.ValidateAsync(state.Command, cancellationToken);
                return validationResult.IsValid
                    ? F.Right(state)
                    : F.Left(Error.Validation("用户修改命令校验失败", validationResult.Errors.Select(error => error.ErrorMessage).ToArray()));
            }

            public Either<Error, UserModifyState> EnsureRolesExistEither()
            {
                return UserWriteAccess.RolesExist(state.Command.Roles, state.AvailableRoles)
                    ? F.Right(state)
                    : F.Left(UserWriteAccess.InvalidRoles());
            }

            public Either<Error, UserModifyReadyState> EnsureExistingUserEither()
                => state.ExistingUser is null || state.ExistingUser.IsTransient()
                    ? F.Left(Error.NotFound(ExceptionConsts.UserNotExisted, [$"Account={state.Command.Account}"]))
                    : F.Right(new UserModifyReadyState(state.Command, state.CurrentUser, state.AvailableRoles, state.ExistingUser));
        }

        extension(UserModifyReadyState state)
        {
            public Either<Error, UserModifyExecution> ToExecutionEither(IUserPasswordService userPasswordService)
            {
                var selected = state.Command.Roles.Select(role => role.Id).ToHashSet();
                var roles = state.AvailableRoles.Where(role => selected.Contains(role.Id)).ToList();
                return state.BuildChanges(roles, userPasswordService).Map(user => new UserModifyExecution(user));
            }

            internal Either<Error, User> BuildChanges(List<Role> roles, IUserPasswordService userPasswordService)
                => EitherExtensions.Try(() =>
                {
                    ArgumentNullException.ThrowIfNull(userPasswordService);

                    var user = new User(
                        state.Command.Account,
                        string.Empty,
                        string.Empty,
                        false,
                        state.Command.Telephone,
                        state.CurrentUser.Id,
                        state.CurrentUser.Id,
                        state.Command.Email,
                        state.Command.UserName,
                        string.Empty,
                        string.Empty);

                    var password = state.Command.Passowrd;
                    if (!string.IsNullOrEmpty(password))
                    {
                        user.SetPasswordHash(userPasswordService.HashPassword(user, password));
                    }

                    user.AddRoles(roles);
                    return user;
                }, code: "user.modify.mapping")
                .MapLeft(error => error with { Message = "用户修改命令映射为领域对象失败" });
        }
    }
}
