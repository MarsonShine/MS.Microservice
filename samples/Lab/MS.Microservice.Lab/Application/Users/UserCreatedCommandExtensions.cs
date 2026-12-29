using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Extension;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Validations;
using MS.Microservice.Lab.Infrastructure.Applications.Users;

namespace MS.Microservice.Lab.Application.Users
{
    /// <summary>
    /// 基于 .NET 10 <c>extension</c> 语法，为创建用户命令补充函数式转换能力。
    /// 这些方法只负责纯计算：校验结果转化、角色合法性检查、DTO 到聚合的映射。
    /// </summary>
    public static class UserCreatedCommandExtensions
    {
        extension(UserCreatedCommand request)
        {
            /// <summary>
            /// 将 FluentValidation 的结果映射为“可选错误”。
            /// None 表示校验通过；Some(message) 表示存在校验错误。
            /// </summary>
            public async Task<Option<string>> ValidateAsync(CancellationToken cancellationToken = default)
            {
                var validator = new UserCreatedCommandValidator();
                var validationResult = await validator.ValidateAsync(request, cancellationToken);
                return validationResult.IsValid
                    ? F.None
                    : (Option<string>)F.Some(validationResult.ToString());
            }

            public async Task<Result<UserCreatedCommand>> ValidateResultAsync(CancellationToken cancellationToken = default)
            {
                var validator = new UserCreatedCommandValidator();
                var validationResult = await validator.ValidateAsync(request, cancellationToken);
                return validationResult.IsValid
                    ? Result<UserCreatedCommand>.Success(request)
                    : Result<UserCreatedCommand>.Fail(new ArgumentException(validationResult.ToString()));
            }

            public async Task<Either<Error, UserCreatedCommand>> ValidateEitherAsync(CancellationToken cancellationToken = default)
            {
                var validator = new UserCreatedCommandValidator();
                var validationResult = await validator.ValidateAsync(request, cancellationToken);
                return validationResult.IsValid
                    ? F.Right(request)
                    : F.Left(Error.Validation("用户创建命令校验失败", validationResult.Errors.Select(error => error.ErrorMessage).ToArray()));
            }

            /// <summary>
            /// 确认命令中的角色 Id 都存在于领域层给出的角色集合中。
            /// 成功时返回原命令，便于继续进入函数式管道；失败时返回 None。
            /// </summary>
            public Option<UserCreatedCommand> EnsureRolesExist(IReadOnlyCollection<Role> roles)
            {
                if (request.Roles.Count == 0)
                {
                    return F.Some(request);
                }

                var roleIds = roles.Select(role => role.Id).ToHashSet();
                return request.Roles.All(role => roleIds.Contains(role.Id))
                    ? F.Some(request)
                    : F.None;
            }

            public Result<UserCreatedCommand> EnsureRolesExistResult(IReadOnlyCollection<Role> roles)
                => request.EnsureRolesExist(roles).Match(
                    none: () => Result<UserCreatedCommand>.Fail(new ArgumentException("错误的角色参数")),
                    some: Result<UserCreatedCommand>.Success);

            public Either<Error, UserCreatedCommand> EnsureRolesExistEither(IReadOnlyCollection<Role> roles)
                => request.EnsureRolesExist(roles).Match<Either<Error, UserCreatedCommand>>(
                    none: () => (Either<Error, UserCreatedCommand>)F.Left(UserWriteAccess.InvalidRoles()),
                    some: validRequest => (Either<Error, UserCreatedCommand>)F.Right(validRequest));

            /// <summary>
            /// 将 API 命令映射为领域聚合。
            /// 该转换保持纯函数特征，不做 IO，只做数据塑形。
            /// </summary>
            public User ToDomainUser(CurrentUser currentUser)
                => request.ToDomainUser(currentUser,
                    request.Roles.Select(role => new Role(role.Id, role.Name ?? string.Empty, string.Empty)).ToList());

            private User ToDomainUser(CurrentUser currentUser, List<Role> roles)
            {
                var user = new User(
                    request.Account,
                    request.Passowrd,
                    string.Empty,
                    false,
                    request.Telephone,
                    currentUser.Id,
                    currentUser.Id,
                    request.Email,
                    request.UserName,
                    request.Account,
                    string.Empty);

                user.AddRoles(roles);
                return user;
            }

            internal Either<Error, User> ToDomainUserEither(CurrentUser currentUser, List<Role> roles)
                => EitherExtensions.Try(() => request.ToDomainUser(currentUser, roles), code: "user.mapping")
                    .MapLeft(error => error with { Message = "用户命令映射为领域对象失败" });

            public Result<User> ToDomainUserResult(CurrentUser currentUser)
                => ResultExtensions.Try(() => request.ToDomainUser(currentUser));

            public Either<Error, User> ToDomainUserEither(CurrentUser currentUser)
                => EitherExtensions.Try(() => request.ToDomainUser(currentUser), code: "user.mapping")
                    .MapLeft(error => error with { Message = "用户命令映射为领域对象失败" });
        }
    }
}
