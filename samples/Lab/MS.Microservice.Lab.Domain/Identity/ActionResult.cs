using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using System.Linq;

namespace MS.Microservice.Domain.Identity
{
    public class ActionResult
    {
        public int[] Roles
        {
            get;
        }
        public string[] Actions
        {
            get;
        }

        public ActionResult(int[] roles, string[] actions)
        {
            Roles = roles;
            Actions = actions.Where(LabPermissions.Registered.Contains).Distinct(StringComparer.Ordinal).ToArray();
        }

        public ActionResult(User user)
            : this(user.Roles.Select(role => role.Id).ToArray(),
                user.Roles.SelectMany(role => role.Actions).Select(action => action.Path).OfType<string>().ToArray())
        {
        }
    }
}
