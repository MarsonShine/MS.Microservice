using Microsoft.EntityFrameworkCore;
using MS.Microservice.Tasks.EFCore;

namespace MS.Microservice.Lab.Application.Tools;

internal sealed class LabTasksDbContext(DbContextOptions<LabTasksDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddTaskCenter();
}
