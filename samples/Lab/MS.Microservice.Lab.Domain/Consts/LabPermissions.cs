namespace MS.Microservice.Domain.Consts;

public static class LabPermissions
{
    public const string MessagingOperations = "lab/messaging/operations";
    public const string ReadPermissions = "account.permissions.read";
    public const string ReadUsers = "users.read";
    public const string CreateUsers = "users.create";
    public const string UpdateUsers = "users.update";
    public const string ReadRoles = "roles.read";
    public const string ResetPassword = "users.password.reset";
    public const string AssignRoles = "users.roles.assign";

    /// <summary>将旧版 MVC 权限路径转换为稳定的权限码，未识别的路径保留原有含义。</summary>
    public static string Normalize(string path)
    {
        var value = path.Trim().Trim('/');
        return value.ToLowerInvariant() switch
        {
            "account/auth" => ReadPermissions,
            "user/list" => ReadUsers,
            "user/createuser" => CreateUsers,
            "user/modify" or "user/modifyfunctional" => UpdateUsers,
            "user/rolelist" => ReadRoles,
            _ => value
        };
    }
}
