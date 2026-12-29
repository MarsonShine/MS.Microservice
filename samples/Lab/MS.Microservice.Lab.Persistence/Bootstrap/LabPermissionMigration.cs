using System.Data;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Persistence.EFCore.DbContext;

namespace MS.Microservice.Lab.Persistence;

public static class LabPermissionMigration
{
    /// <summary>将已登记的旧路径改为权限码，保留动作 ID 和角色关联。不同路径映射到同一码时整批中止。</summary>
    public static async Task<int> NormalizeAsync(ActivationDbContext context, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var actions = await context.Actions.ToListAsync(cancellationToken);
        var groups = actions.GroupBy(action => LabPermissions.GetCode(action.Path!));
        foreach (var group in groups)
        {
            if (group.Key is null)
            {
                continue;
            }

            if (group.Select(action => action.Path).Distinct(StringComparer.Ordinal).Skip(1).Any())
            {
                throw new InvalidOperationException(
                    $"Permission {group.Key} has conflicting action IDs: {string.Join(", ", group.Select(action => action.Id))}.");
            }
        }

        foreach (var action in actions)
        {
            action.Path = LabPermissions.GetCode(action.Path!) ?? action.Path;
        }

        var changed = await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return changed;
    }
}
