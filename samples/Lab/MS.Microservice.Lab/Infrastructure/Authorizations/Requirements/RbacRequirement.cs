using Microsoft.AspNetCore.Authorization;

namespace MS.Microservice.Lab.Infrastructure.Authorizations.Requirements
{
    public class RbacRequirement : IAuthorizationRequirement
    {
        /// <summary>保留旧策略的签发者信息。可信来源由 JWT Bearer 在认证阶段校验。</summary>
        public string[] Issuers
        {
            get;
        }
        public string Path
        {
            get;
        }
        public string ClaimType
        {
            internal get; set;
        }

        internal RbacRequirement(string permission)
            : this([], MS.Microservice.Core.Identity.JwtClaimTypes.Role, permission)
        {
        }

        public RbacRequirement(string[] issuers, string claimType, string path)
        {
            Issuers = issuers ?? throw new ArgumentNullException(nameof(issuers));
            ClaimType = claimType ?? throw new ArgumentNullException(claimType);
            Path = path ?? throw new ArgumentNullException(path);
        }
    }
}
