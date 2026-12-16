using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Tasks.EFCore;

namespace MS.Microservice.Tasks.Tests;

internal sealed class JobDatabase : IAsyncDisposable
{
    private Action<IServiceCollection>? _configure;
    private IInterceptor[] _interceptors = [];
    private SqliteConnection? _anchor;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ms-job-store-tests-" + Guid.NewGuid().ToString("N"));
    public ServiceProvider Services { get; private set; } = null!;
    public JobClock Clock { get; } = new();
    public string ConnectionString => "Data Source=" + Path.Combine(_directory, "jobs.db") + ";Pooling=false";

    public static async Task<JobDatabase> CreateAsync(Action<IServiceCollection>? configure = null, params IInterceptor[] interceptors)
    {
        var fixture = new JobDatabase { _configure = configure, _interceptors = interceptors };
        Directory.CreateDirectory(fixture._directory);
        fixture.Services = fixture.CreateProvider();
        try
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobTestContext>().Database.EnsureCreatedAsync();
            await fixture.OpenAnchorAsync();
            return fixture;
        }
        catch { await fixture.DisposeAsync(); throw; }
    }

    // Polls and worker writes use independent unpooled connections. Keep WAL files open
    // for the fixture lifetime, closing them on a real restart and before directory cleanup.
    private async Task OpenAnchorAsync()
    {
        _anchor = new SqliteConnection(ConnectionString);
        await _anchor.OpenAsync();
        await using var command = _anchor.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_schema";
        await command.ExecuteScalarAsync();
    }

    public async Task RestartAsync()
    {
        await Services.DisposeAsync();
        await _anchor!.DisposeAsync();
        Services = CreateProvider();
        await OpenAnchorAsync();
    }

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddDbContext<JobTestContext>(options => options.UseSqlite(ConnectionString).AddInterceptors(_interceptors));
        services.AddEfCoreJobStore<JobTestContext>();
        _configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (Services is not null)
        {
            await Services.DisposeAsync();
        }

        if (_anchor is not null)
        {
            await _anchor.DisposeAsync();
        }

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}

internal sealed class JobClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 10, 14, 4, 5, 6, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now.AddTicks(1234567);
    public void Advance(TimeSpan elapsed) => _now += elapsed;
}

internal sealed class JobTestContext(DbContextOptions<JobTestContext> options) : DbContext(options)
{
    public DbSet<BusinessRecord> Business => Set<BusinessRecord>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.AddTaskCenter();
        model.Entity<BusinessRecord>().HasKey(entry => entry.Id);
    }
}

internal sealed class BusinessRecord
{
    public Guid Id
    {
        get; set;
    }
    public string Value { get; set; } = "";
}
