using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Infrastructure.Applications.Users;

namespace MS.Microservice.Lab.Application.Users;

public class UserCreateAppService(
    IUserDomainService userDomainService,
    CurrentUserResolver currentUserResolver,
    IUserPasswordService userPasswordService) : IUserCreateAppService
{
    public async Task<Either<Error, bool>> CreateAsync(UserCreatedCommand request, CancellationToken cancellationToken = default)
    {
        var current = await currentUserResolver.CurrentUserEitherAsync(cancellationToken);
        if (current.IsLeft)
        {
            return F.Left(current.Left);
        }

        return await request.ValidateEitherAsync(cancellationToken)
            .BindAsync(command => UserWriteAccess.ResolveRolesAsync(currentUserResolver, userDomainService, current.Right.Id, null, command.Roles, cancellationToken))
            .Bind(roles => request.ToDomainUserEither(current.Right, roles))
            .BindAsync(user =>
            {
                user.SetPasswordHash(userPasswordService.HashPassword(user, user.Password!));
                return userDomainService.CreateUserEitherAsync(user, cancellationToken);
            });
    }
}
