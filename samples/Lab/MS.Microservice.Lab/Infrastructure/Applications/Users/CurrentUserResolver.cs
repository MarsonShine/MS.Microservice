using MS.Microservice.Core;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Domain.Services.Interfaces;
using System.Threading;
using System.Threading.Tasks;

namespace MS.Microservice.Lab.Infrastructure.Applications.Users
{
    public class CurrentUserResolver
    {
        private readonly HttpContext _httpContext;
        private readonly IUserDomainService _userDomainService;
        private readonly IUserAccountIdLookup? _lookup;

        public CurrentUserResolver(IHttpContextAccessor httpContextAccessor, IUserDomainService userDomainService, IUserAccountIdLookup lookup)
            : this(httpContextAccessor, userDomainService)
        {
            _lookup = lookup;
        }

        public CurrentUserResolver(IHttpContextAccessor httpContextAccessor, IUserDomainService userDomainService)
        {
            Check.NotNull(httpContextAccessor, nameof(httpContextAccessor));
            if (httpContextAccessor.HttpContext == null)
            {
                throw new ArgumentException(nameof(HttpContext));
            }

            _httpContext = httpContextAccessor.HttpContext;
            _userDomainService = userDomainService;
        }

        [Obsolete("Use CurrentUserAsync to avoid blocking the calling thread.")]
        public CurrentUser? CurrentUser()
        {
            if (_lookup is null)
            {
                // Legacy callers constructed with an asynchronous service only.
                return Task.Run(() => CurrentUserAsync()).GetAwaiter().GetResult();
            }

            return EitherExtensions.Try(() =>
            {
                var claims = ReadClaims();
                var id = _lookup.FindFzAccountId(claims.Phone);
                return new CurrentUser(id is > 0 ? id.Value : claims.Id, claims.Name, "", claims.Phone, []);
            }, "user.current").Match(left: _ => (CurrentUser?)null, right: user => user);
        }

        private (int Id, string Name, string Phone) ReadClaims()
        {
            var principal = _httpContext.User;
            var id = principal.FindFirst(claim => claim.Type == JwtClaimTypes.Id)?.Value
                ?? throw new InvalidOperationException("当前请求缺少用户身份。");
            var name = principal.FindFirst(claim => claim.Type == JwtClaimTypes.NickName)?.Value
                ?? throw new InvalidOperationException("当前请求缺少用户昵称。");
            var phone = principal.FindFirst(claim => claim.Type == JwtClaimTypes.PhoneNumber)?.Value
                ?? throw new InvalidOperationException("当前请求缺少用户手机号。");
            return (int.Parse(id), name, phone);
        }

        public async Task<CurrentUser?> CurrentUserAsync(CancellationToken cancellationToken = default)
        {
            var result = await CurrentUserEitherAsync(cancellationToken);
            return result.Match(
                left: _ => (CurrentUser?)null,
                right: user => user);
        }

        public Task<Either<Error, CurrentUser>> CurrentUserEitherAsync(CancellationToken cancellationToken = default)
        {
            return EitherExtensions.TryAsync(async () =>
            {
                var claims = ReadClaims();
                var user = await _userDomainService.FindFzAccountAsync(claims.Phone, cancellationToken);
                var id = user is not null && !user.IsTransient() ? user.Id : claims.Id;
                return new CurrentUser(id, claims.Name, "", claims.Phone, []);
            }, code: "user.current");
        }

        public async Task<Result<CurrentUser>> CurrentUserResultAsync(CancellationToken cancellationToken = default)
        {
            var either = await CurrentUserEitherAsync(cancellationToken);
            return either.Match(
                left: error => Result<CurrentUser>.Fail(new InvalidOperationException(error.ToDisplayMessage())),
                right: Result<CurrentUser>.Success);
        }
    }
}
