using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;

namespace MS.Microservice.Domain.Managers
{
    [System.Obsolete("Use IUserDomainService for user operations.")]
    public class UserManager
    {

        public UserManager(IUserRepository userRepository)
        {
            _ = userRepository;
        }
    }
}
