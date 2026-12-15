using Microsoft.EntityFrameworkCore;
using MS.Microservice.Core.IO;
using MS.Microservice.Infrastructure.Utils;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Tasks;
using MS.Microservice.Tasks.EFCore;

namespace MS.Microservice.Lab.Application.Tools;

internal sealed class CsvTransferFiles(string root, string databasePath)
{
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    internal Task<bool> IsAvailableAsync(CancellationToken token) => LabCsvDatabase.IsInitializedAsync(databasePath, token);

    internal async Task EnsureAvailableAsync(CancellationToken token)
    {
        if (!await IsAvailableAsync(token))
        {
            throw new ToolDependencyException("ToolDemos:DataTransferDirectory（先运行 Lab.DatabaseMigrator --context data-transfer）");
        }
    }

    internal static string ResultUrl(Guid jobId) => $"/api/lab/tools/tasks/csv/{jobId}/result";

    internal async Task<string> WriteAsync(LabCsvDatabase database, JobExecutionContext execution,
        IAsyncEnumerable<IReadOnlyList<string?>> rows, CancellationToken cancellationToken)
    {
        var artifact = new CsvJobArtifact
        {
            Scope = execution.Scope,
            JobId = execution.JobId,
            Attempt = execution.AttemptNumber,
            FileKey = StoredFileKey.Create(".csv")
        };
        database.Artifacts.Add(artifact);
        await database.SaveChangesAsync(cancellationToken);
        database.ChangeTracker.Clear();

        var directory = AttemptDirectory(artifact);
        Directory.CreateDirectory(directory);
        var scratch = Path.Combine(directory, "result.tmp");
        await using var staged = new FileStream(scratch, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await CsvHelper.WriteRowsAsync(staged, rows, CsvTransfer.Format, cancellationToken);
        if (staged.Length > ToolDemoFiles.MaximumFileBytes)
        {
            throw new InvalidDataException("CSV 结果超过 20 MiB。");
        }

        staged.Position = 0;
        await new LocalFileStorage(directory).WriteNewAsync(artifact.FileKey, staged, cancellationToken);
        return ResultUrl(execution.JobId);
    }

    internal Task<Stream> OpenAsync(CsvJobArtifact artifact, CancellationToken token)
        => new LocalFileStorage(AttemptDirectory(artifact)).OpenReadAsync(artifact.FileKey, token);

    internal void Delete(CsvJobArtifact artifact)
    {
        var directory = AttemptDirectory(artifact);
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private string AttemptDirectory(CsvJobArtifact artifact) => Path.Combine(root, DemoFileStore.OwnerTag(artifact.Scope),
        artifact.JobId.ToString("N"), artifact.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

internal sealed class CsvTransferCleanup(IServiceScopeFactory scopes, CsvTransferFiles files, TimeProvider clock,
    ILogger<CsvTransferCleanup> logger) : BackgroundService
{
    private long _after;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ScanAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Could not clean Lab CSV files; the next pass will retry.");
            }
        }
    }

    internal async Task ScanAsync(CancellationToken token)
    {
        if (!await files.IsAvailableAsync(token))
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<LabCsvDatabase>();
        var jobs = scope.ServiceProvider.GetRequiredService<EfCoreJobStore<LabTasksDbContext>>();
        var artifacts = await database.Artifacts.Where(item => item.Id > _after).OrderBy(item => item.Id).Take(64).ToArrayAsync(token);
        var cutoff = clock.GetUtcNow() - CsvTransferFiles.Retention;
        foreach (var artifact in artifacts)
        {
            var job = await jobs.GetStatusAsync(artifact.Scope, artifact.JobId, token);
            if (job is not null && (job.State is JobState.Queued or JobState.Running
                || job.State == JobState.Succeeded && job.AttemptCount == artifact.Attempt && job.FinishedAtUtc > cutoff))
            {
                continue;
            }

            try
            {
                files.Delete(artifact);
                database.Artifacts.Remove(artifact);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Could not delete CSV files for job {JobId} attempt {Attempt}.", artifact.JobId, artifact.Attempt);
            }
        }

        await database.SaveChangesAsync(token);
        _after = artifacts.Length == 64 ? artifacts[^1].Id : 0;
    }
}
