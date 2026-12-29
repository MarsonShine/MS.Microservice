using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using System.Collections.Generic;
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
            Actions = actions.Select(LabPermissions.Normalize).Where(path => path.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public ActionResult(User user)
        {
            Roles = user.Roles
            .Select(r => r.Id)
            .ToArray();

            List<string> acts = new List<string>();
            foreach (var r in user.Roles)
            {
                acts.AddRange(r.Actions.Select(a => a.Path!));
            }
            Actions = acts.Distinct().ToArray();
        }
    }
}
