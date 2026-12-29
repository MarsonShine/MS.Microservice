using System.Collections.Frozen;

namespace MS.Microservice.Domain.Consts;

public static class LabPermissions
{
    public const string CreateOrders = "orders.create";
    public const string ManageOrders = "orders.manage";
    public const string MessagingOperations = "lab/messaging/operations";
    public const string ReadPermissions = "account.permissions.read";
    public const string ReadUsers = "users.read";
    public const string CreateUsers = "users.create";
    public const string UpdateUsers = "users.update";
    public const string ReadRoles = "roles.read";
    public const string ResetPassword = "users.password.reset";
    public const string AssignRoles = "users.roles.assign";

    private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Account/Auth"] = ReadPermissions,
        ["User/List"] = ReadUsers,
        ["User/CreateUser"] = CreateUsers,
        ["User/Modify"] = UpdateUsers,
        ["User/ModifyFunctional"] = UpdateUsers,
        ["User/RoleList"] = ReadRoles,
        [ReadPermissions] = ReadPermissions,
        [ReadUsers] = ReadUsers,
        [CreateUsers] = CreateUsers,
        [UpdateUsers] = UpdateUsers,
        [ReadRoles] = ReadRoles,
        [ResetPassword] = ResetPassword,
        [AssignRoles] = AssignRoles,
        [CreateOrders] = CreateOrders,
        [ManageOrders] = ManageOrders,
        [MessagingOperations] = MessagingOperations
    };

    /// <summary>列出 Lab 策略和权限清单共同认可的权限码。数据库中的授权必须与权限码完全一致。</summary>
    public static IReadOnlySet<string> Registered
    {
        get;
    } = Codes.Values.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>查找 Lab 已登记的权限码。未登记的路径返回 null，迁移时保留原值。</summary>
    public static string? GetCode(string path) => Codes.GetValueOrDefault(path.Trim().Trim('/'));

    /// <summary>按旧版规则去除首尾空白和斜杠，并将已登记的 MVC 路径转换为权限码。</summary>
    public static string Normalize(string path) => GetCode(path) ?? path.Trim().Trim('/');
}
