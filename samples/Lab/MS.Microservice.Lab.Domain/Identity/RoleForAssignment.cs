using MS.Microservice.Domain.Aggregates.IdentityModel;

namespace MS.Microservice.Domain.Identity;

/// <summary>将待分配的角色和管理权限标记一起读出，授权和保存使用同一条角色记录。</summary>
public sealed record RoleForAssignment(Role Role, bool IsProtected);
