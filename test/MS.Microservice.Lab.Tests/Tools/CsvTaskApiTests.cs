using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Tasks;

namespace MS.Microservice.Lab.Tests.Tools;

[Collection("Tool demos")]
public sealed class CsvTaskApiTests
{
    private const string CsvTasks = "/api/lab/tools/tasks/csv";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task MissingCsvSchemaRequiresTheExplicitMigrator()
    {
        using var host = new ToolDemoTestHost(includeTaskCenter: true);
        using var unavailable = await host.Client.PostAsJsonAsync($"{CsvTasks}/export", new CsvExportRequest(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.False(File.Exists(Path.Combine(host.Root, ".tools/data-transfer", CsvTransfer.DatabaseName)));
    }

    [Fact]
    public async Task ImportAndExportPublishOnlyTheirOwnCompletedResult()
    {
        var jobId = Guid.NewGuid();
        var resultUrl = $"{CsvTasks}/{jobId}/result";
        var fence = new BeforeFinalization(resultUrl);
        using var host = new ToolDemoTestHost(includeTaskCenter: true, initializeCsv: true,
            configureServices: services => services.AddDbContext<LabTasksDbContext>(options => options.AddInterceptors(fence)));
        const string csv = "编号,名称,数量,单价\r\n101,铅笔,2,1.50\r\n102,练习本,-1,3.00\r\n103,橡皮,4,2.00\r\n";
        var file = await UploadAsync(host, csv);
        var request = new CsvImportRequest(file.Key, jobId);
        using var submitted = await host.Client.PostAsJsonAsync($"{CsvTasks}/import", request);
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        using var same = await host.Client.PostAsJsonAsync($"{CsvTasks}/import", request);
        Assert.Equal(jobId, (await same.Content.ReadFromJsonAsync<DemoJob>())!.JobId);
        using var conflict = await host.Client.PostAsJsonAsync($"{CsvTasks}/import", new CsvImportRequest(Guid.NewGuid().ToString("N") + ".csv", jobId));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        try
        {
            await fence.Reached.Task.WaitAsync(Deadline);
            Assert.Single(Directory.GetFiles(Path.Combine(host.Root, ".tools/data-transfer/results"), "*.csv", SearchOption.AllDirectories));
            using var premature = await host.Client.GetAsync(resultUrl);
            Assert.Equal(HttpStatusCode.NotFound, premature.StatusCode);
            await host.Services.GetRequiredService<CsvTransferCleanup>().ScanAsync(CancellationToken.None);
            Assert.Single(Directory.GetFiles(Path.Combine(host.Root, ".tools/data-transfer/results"), "*.csv", SearchOption.AllDirectories));
        }
        finally
        {
            fence.Release.TrySetResult();
        }

        var import = await WaitAsync(host, jobId);
        Assert.Equal(JobState.Succeeded, import.State);
        Assert.Equal(resultUrl, import.ResultReference);
        Assert.Equal(new CsvImportSummary(2, 1), await host.Client.GetFromJsonAsync<CsvImportSummary>($"{CsvTasks}/{jobId}/import-summary"));
        Assert.Equal("记录号,列号,错误码\r\n3,3,quantity\r\n", await host.Client.GetStringAsync(resultUrl));

        using var exported = await host.Client.PostAsJsonAsync($"{CsvTasks}/export", new CsvExportRequest(jobId));
        Assert.Equal(HttpStatusCode.Accepted, exported.StatusCode);
        var export = await WaitAsync(host, (await exported.Content.ReadFromJsonAsync<DemoJob>())!.JobId);
        Assert.Equal(JobState.Succeeded, export.State);
        Assert.Equal("编号,名称,数量,单价\r\n101,铅笔,2,1.5\r\n103,橡皮,4,2.0\r\n", await host.Client.GetStringAsync(export.ResultReference));

        host.Client.DefaultRequestHeaders.Remove("X-Test-User");
        host.Client.DefaultRequestHeaders.Add("X-Test-User", "bob");
        using var otherResult = await host.Client.GetAsync(resultUrl);
        Assert.Equal(HttpStatusCode.NotFound, otherResult.StatusCode);
        using var otherExport = await host.Client.PostAsJsonAsync($"{CsvTasks}/export", new CsvExportRequest(jobId));
        Assert.Equal(HttpStatusCode.NotFound, otherExport.StatusCode);
    }

    [Fact]
    public async Task CancellationAfterFirstCommitKeepsThatBatchAndReclaimsItsFiles()
    {
        var fence = new FirstBatchCommitted();
        using var host = new ToolDemoTestHost(includeTaskCenter: true, initializeCsv: true,
            configureServices: services => services.AddDbContext<LabCsvDatabase>(options => options.AddInterceptors(fence)));
        var csv = "编号,名称,数量,单价\r\n" + string.Concat(Enumerable.Range(1, CsvTransfer.BatchSize + 1)
            .Select(id => $"{id},铅笔,2,1.50\r\n"));
        var file = await UploadAsync(host, csv);
        using var submitted = await host.Client.PostAsJsonAsync($"{CsvTasks}/import", new CsvImportRequest(file.Key));
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        var jobId = (await submitted.Content.ReadFromJsonAsync<DemoJob>())!.JobId;
        await fence.Reached.Task.WaitAsync(Deadline);
        using var cancelled = await host.Client.PostAsync($"/api/lab/tools/tasks/{jobId}/cancel", null);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(JobState.Cancelled, (await WaitAsync(host, jobId)).State);
        Assert.Equal(new CsvImportSummary(CsvTransfer.BatchSize, 0),
            await host.Client.GetFromJsonAsync<CsvImportSummary>($"{CsvTasks}/{jobId}/import-summary"));
        using var download = await host.Client.GetAsync($"{CsvTasks}/{jobId}/result");
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        using var retry = await host.Client.PostAsync($"/api/lab/tools/tasks/{jobId}/retry", null);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);

        var attemptDirectory = Assert.Single(Directory.GetDirectories(Path.Combine(host.Root, ".tools/data-transfer/results"), "1",
            SearchOption.AllDirectories));
        await File.WriteAllTextAsync(Path.Combine(attemptDirectory, "abandoned.tmp"), "incomplete");
        await host.Services.GetRequiredService<CsvTransferCleanup>().ScanAsync(CancellationToken.None);
        Assert.False(Directory.Exists(attemptDirectory));
    }

    private static async Task<DemoStoredFile> UploadAsync(ToolDemoTestHost host, string csv)
    {
        using var form = new MultipartFormDataContent();
        ToolDemoHttpFiles.AddFile(form, Encoding.UTF8.GetBytes(csv), "File", "products.csv", "text/csv");
        using var response = await host.Client.PostAsync("/api/lab/tools/files", form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DemoStoredFile>())!;
    }

    private static async Task<DemoJob> WaitAsync(ToolDemoTestHost host, Guid id)
    {
        using var deadline = new CancellationTokenSource(Deadline);
        while (true)
        {
            var job = (await host.Client.GetFromJsonAsync<DemoJob>($"/api/lab/tools/tasks/{id}", deadline.Token))!;
            if (job.State is not (JobState.Running or JobState.Queued))
            {
                return job;
            }

            await Task.Delay(50, deadline.Token);
        }
    }

    private sealed class BeforeFinalization(string resultUrl) : DbCommandInterceptor
    {
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, resultUrl))
                && Reached.TrySetResult())
            {
                await Release.Task.WaitAsync(Deadline, cancellationToken);
            }

            return result;
        }
    }

    private sealed class FirstBatchCommitted : SaveChangesInterceptor
    {
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<ImportedCsvRow>().Any() && Reached.TrySetResult())
            {
                await Task.Delay(Deadline, cancellationToken);
            }

            return result;
        }
    }
}
