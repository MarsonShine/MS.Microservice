using Microsoft.EntityFrameworkCore;
using MS.Microservice.Core.Auditing;
using MS.Microservice.Core.Security.SensitiveData;
using MS.Microservice.Persistence.EFCore.Auditing;

namespace MS.Microservice.Lab.Application.Tools;

internal sealed class SensitiveDemoContext(DbContextOptions<SensitiveDemoContext> options, AuditOperationContext operation)
    : AuditedDbContext(options, operation)
{
    internal DbSet<SensitiveDemoEntity> Records => Set<SensitiveDemoEntity>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.AddAuditRecords();
        model.Entity<SensitiveDemoEntity>().HasKey(value => value.Id);
        model.Entity<SensitiveDemoEntity>().Property(value => value.Id).ValueGeneratedNever();
        model.Entity<SensitiveDemoEntity>().AuditChanges("sensitive-demo", value => new { value.Phone, value.Email, value.InternalNote });
    }
}
internal sealed class SensitiveDemoEntity
{
    public Guid Id
    {
        get; set;
    }
    public string Scope { get; set; } = "";
    public string Name { get; set; } = "";
    [Sensitive(SensitiveKind.Phone)] public string Phone { get; set; } = "";
    [Sensitive(SensitiveKind.Email)] public string Email { get; set; } = "";
    [Sensitive(SensitiveKind.Secret)] public string InternalNote { get; set; } = "";
}
