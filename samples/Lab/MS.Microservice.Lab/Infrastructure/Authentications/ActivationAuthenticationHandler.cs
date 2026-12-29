using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using MS.Microservice.Domain.Identity;
using System.Text.Encodings.Web;

namespace MS.Microservice.Lab.Infrastructure.Authentications
{
    public class ActivationAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public ActivationAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
            IOptions<IdentityOptions> identityOptionsAccessor,
            ILoggerFactory logger,
            UrlEncoder encoder) : base(options, logger, encoder)
        {
            ArgumentNullException.ThrowIfNull(identityOptionsAccessor);
        }

        protected override Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> HandleAuthenticateAsync()
        {
            // 旧方案只能转交给已配置的 Bearer 方案，避免绕过统一的账号状态检查。
            if (Scheme.Name == JwtBearerDefaults.AuthenticationScheme)
            {
                return Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.Fail("Invalid authentication scheme."));
            }

            return Context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        }
    }
}
