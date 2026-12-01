using System.Data;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace MS.Microservice.Persistence.SqlSugar.DbContext;

internal sealed class RepositoryTransaction
{
    // Different repositories can participate in the same physical transaction.
    private static readonly ConditionalWeakTable<IDbTransaction, RepositoryTransaction> Owned = new();
    private int _depth = 1;
    private bool _rollbackOnly;

    internal static Task BeginAsync(Func<IAdo> resolveAdo)
    {
        // SqlSugarScope initializes Ado in the current async flow. Resolve it before entering an async method.
        try
        {
            return BeginOrJoinAsync(resolveAdo());
        }
        catch (Exception error)
        {
            return Task.FromException(error);
        }
    }

    private static async Task BeginOrJoinAsync(IAdo ado)
    {
        if (ado.Transaction is { } current)
        {
            if (!Owned.TryGetValue(current, out var owner))
            {
                throw new InvalidOperationException("The repository cannot start a unit of work inside an externally owned SqlSugar transaction.");
            }
            owner._depth++;
            return;
        }

        await ado.BeginTranAsync();
        Owned.Add(ado.Transaction, new RepositoryTransaction());
    }

    internal static async Task FinishAsync(IAdo ado, bool commit)
    {
        if (ado.Transaction is not { } current)
        {
            return;
        }

        var rejected = false;
        if (Owned.TryGetValue(current, out var owner))
        {
            owner._rollbackOnly |= !commit;
            if (owner._depth > 1)
            {
                owner._depth--;
                return;
            }
            rejected = commit && owner._rollbackOnly;
        }

        try
        {
            if (commit && !rejected)
            {
                await ado.CommitTranAsync();
            }
            else
            {
                await ado.RollbackTranAsync();
            }
        }
        catch
        {
            // A failed commit (for example, a deferred constraint) can leave this same transaction usable.
            if (!ReferenceEquals(current, ado.Transaction))
            {
                Owned.Remove(current);
            }
            throw;
        }
        Owned.Remove(current);
        if (rejected)
        {
            throw new InvalidOperationException("A nested SqlSugar unit of work failed; the transaction was rolled back.");
        }
    }
}
