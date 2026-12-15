using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using MS.Microservice.MultiTenancy.Abstractions;

namespace MS.Microservice.MultiTenancy.EFCore;

public interface ITenantRow
{
    string TenantId
    {
        get; set;
    }
}

public abstract class TenantDbContext(DbContextOptions options, TenantScope tenant) : DbContext(options)
{
    public string TenantId { get; } = tenant.TenantId;

    protected void ProtectTenantRows<TEntity>(EntityTypeBuilder<TEntity> entity) where TEntity : class, ITenantRow
    {
        var key = entity.Metadata.FindPrimaryKey();
        if (key is null || !key.Properties.Any(property => property.Name == nameof(ITenantRow.TenantId)))
        {
            throw new InvalidOperationException("Configure the primary key with TenantId before enabling tenant isolation.");
        }
        entity.Property(row => row.TenantId).ValueGeneratedOnAdd().HasValueGenerator<TenantKeyGenerator>();
        const string filterName = "TenantIsolation";
        Expression<Func<TEntity, bool>> isolation = row => row.TenantId == TenantId;
        var previous = entity.Metadata.GetDeclaredQueryFilters()
            .SingleOrDefault(filter => filter.IsAnonymous || filter.Key == filterName);
        if (previous?.Expression is { } existing)
        {
            var row = isolation.Parameters[0];
            var businessFilter = ReplacingExpressionVisitor.Replace(existing.Parameters[0], row, existing.Body);
            isolation = Expression.Lambda<Func<TEntity, bool>>(Expression.AndAlso(businessFilter, isolation.Body), row);
        }
        if (previous?.IsAnonymous == true)
        {
            entity.HasQueryFilter(isolation);
        }
        else
        {
            entity.HasQueryFilter(filterName, isolation);
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateOwnership();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateOwnership();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ValidateOwnership()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantRow>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                var property = entry.Property(row => row.TenantId);
                if (property.CurrentValue != TenantId || (entry.State != EntityState.Added && property.OriginalValue != TenantId))
                {
                    throw new InvalidOperationException("The row does not belong to the active tenant.");
                }
            }
        }
    }

    private sealed class TenantKeyGenerator : ValueGenerator<string>
    {
        public override bool GeneratesTemporaryValues => false;
        public override string Next(EntityEntry entry) => ((TenantDbContext)entry.Context).TenantId;
    }
}
