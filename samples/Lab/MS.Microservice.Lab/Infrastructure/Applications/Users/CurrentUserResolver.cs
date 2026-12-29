using Microsoft.AspNetCore.Authorization;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Identity;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Domain.Services.Interfaces;

namespace MS.Microservice.Lab.Infrastructure.Applications.Users;

public class CurrentUserResolver
{
    private readonly HttpContext _context;
    private readonly IAuthorizationService? _authorization;

    public CurrentUserResolver(IHttpContextAccessor accessor, IAuthorizationService authorization)
    {
        _context = accessor.HttpContext ?? throw new ArgumentException(nameof(accessor));
        _authorization = authorization;
    }

    // 兼容旧调用方。缺少授权服务时，涉及权限检查的写入一律拒绝。
    public CurrentUserResolver(IHttpContextAccessor httpContextAccessor, IUserDomainService userDomainService)
    {
        _context = httpContextAccessor.HttpContext ?? throw new ArgumentException(nameof(httpContextAccessor));
    }

    public CurrentUserResolver(IHttpContextAccessor httpContextAccessor, IUserDomainService userDomainService, IUserAccountIdLookup lookup)
        : this(httpContextAccessor, userDomainService)
    {
    }

    [Obsolete("Use CurrentUserAsync instead.")]
    public CurrentUser? CurrentUser() => ReadUser().Match(left: _ => (CurrentUser?)null, right: user => user);

    internal Either<Error, CurrentUser> ReadUser(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var principal = _context.User;
        if (!LabClaims.TryGetUserId(principal, out var id))
        {
            return F.Left(Error.Unauthorized("当前请求缺少有效的用户身份。"));
        }

        return F.Right(new CurrentUser(id, principal.FindFirst(JwtClaimTypes.NickName)?.Value ?? "",
            principal.FindFirst(JwtClaimTypes.Email)?.Value ?? "",
            principal.FindFirst(JwtClaimTypes.PhoneNumber)?.Value ?? "", []));
    }

    internal async Task<bool> HasPermissionAsync(string permission)
        => _authorization is not null &&
            (await _authorization.AuthorizeAsync(_context.User, _context, permission)).Succeeded;

    public async Task<CurrentUser?> CurrentUserAsync(CancellationToken cancellationToken = default)
        => (await CurrentUserEitherAsync(cancellationToken)).Match(left: _ => (CurrentUser?)null, right: user => user);

    public Task<Either<Error, CurrentUser>> CurrentUserEitherAsync(CancellationToken cancellationToken = default)
        => cancellationToken.IsCancellationRequested
            ? Task.FromCanceled<Either<Error, CurrentUser>>(cancellationToken)
            : Task.FromResult(ReadUser());

    public async Task<Result<CurrentUser>> CurrentUserResultAsync(CancellationToken cancellationToken = default)
    {
        var either = await CurrentUserEitherAsync(cancellationToken);
        return either.Match(
            left: error => Result<CurrentUser>.Fail(new InvalidOperationException(error.ToDisplayMessage())),
            right: Result<CurrentUser>.Success);
    }
}
