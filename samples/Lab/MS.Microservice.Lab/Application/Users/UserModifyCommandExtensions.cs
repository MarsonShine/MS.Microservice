using MS.Microservice.Core.Extension;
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

    public sealed record UserModifyExecution(User User)
    {
        internal User? ExistingUser
        {
            get; init;
        }
    }

    public static class UserModifyCommandExtensions
    {
        internal static bool RolesExist(UserModifyCommand command, IReadOnlyCollection<Role> roles)
        {
            var ids = roles.Select(role => role.Id).ToHashSet();
            return command.Roles.All(role => ids.Contains(role.Id));
        }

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
                return RolesExist(state.Command, state.AvailableRoles)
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

                    if (state.Command.Passowrd.IsNotNullOrEmpty())
                    {
                        user.SetPasswordHash(userPasswordService.HashPassword(user, state.Command.Passowrd));
                    }

                    if (state.Command.Roles.Count > 0)
                    {
                        var selected = state.Command.Roles.Select(role => role.Id).ToHashSet();
                        user.AddRoles(state.AvailableRoles.Where(role => selected.Contains(role.Id)).ToList());
                    }

                    return new UserModifyExecution(user) { ExistingUser = state.ExistingUser };
                }, code: "user.modify.mapping")
                .MapLeft(error => error with { Message = "用户修改命令映射为领域对象失败" });
        }
    }
}
