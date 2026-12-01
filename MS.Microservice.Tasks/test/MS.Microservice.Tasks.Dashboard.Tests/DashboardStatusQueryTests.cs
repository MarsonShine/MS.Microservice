using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace MS.Microservice.Tasks.Dashboard.Tests;

public sealed class DashboardStatusQueryTests
{
    [Theory]
    [InlineData("list")]
    [InlineData("detail")]
    [InlineData("history")]
    public async Task StatusRequestsLeavePayloadInDatabase(string route)
    {
        var recorder = new QueryRecorder();
        await using var host = await DashboardTestHost.CreateAsync(interceptor: recorder);
        var payload = JsonSerializer.Serialize(new string('x', 128 * 1024));
        var job = await host.SubmitAsync(payload: payload);
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
        var execution = Assert.IsType<JobExecution>(await store.TryStartAsync("alice", job.JobId));
        Assert.True(await store.CompleteAsync(execution.Attempt, "result/ok"));
        Assert.Equal(payload, (await store.GetAsync("alice", job.JobId))!.PayloadJson);
        Assert.Equal(payload, Assert.Single(await store.ListAsync("alice", JobState.Succeeded)).PayloadJson);
        host.Login();
        recorder.Selects.Clear();

        var jobsUrl = "/task-center/api/jobs";
        if (route == "history")
        {
            var history = await host.Client.GetFromJsonAsync<JobAttemptSnapshot[]>($"{jobsUrl}/{job.JobId}/attempts");
            Assert.Equal("result/ok", Assert.Single(history!).ResultReference);
        }
        else
        {
            var status = route == "detail"
                ? await host.Client.GetFromJsonAsync<DashboardJob>($"{jobsUrl}/{job.JobId}")
                : Assert.Single((await host.Client.GetFromJsonAsync<JobList>($"{jobsUrl}?state=Succeeded&take=1"))!.Items);
            Assert.Equal(job.JobId, status!.JobId);
            Assert.Equal(JobState.Succeeded, status.State);
            Assert.Equal("result/ok", status.ResultReference);
            Assert.NotNull(status.FinishedAtUtc);
        }

        var jobSelect = Assert.Single(recorder.Selects, sql => sql.Contains("\"Jobs\"", StringComparison.Ordinal));
        Assert.DoesNotContain("PayloadJson", jobSelect);
        Assert.DoesNotContain("AttemptToken", jobSelect);
        if (route == "history")
        {
            Assert.Contains("EXISTS", jobSelect, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed record JobList(DashboardJob[] Items, bool HasMore);

    [Fact]
    public async Task LegacyStoreAndProjectedStoreReturnTheSameDashboardJson()
    {
        await using var current = await DashboardTestHost.CreateAsync();
        var submitted = await current.SubmitAsync();
        using var scope = current.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
        var execution = Assert.IsType<JobExecution>(await store.TryStartAsync("alice", submitted.JobId));
        Assert.True(await store.ReportProgressAsync(execution.Attempt, 42, "working"));
        Assert.True(await store.CompleteAsync(execution.Attempt, "result/completed"));
        var snapshot = Assert.IsType<JobSnapshot>(await store.GetAsync("alice", submitted.JobId));
        var attempts = await store.GetAttemptsAsync("alice", submitted.JobId);

        var legacyStore = Substitute.For<IJobStore>();
        legacyStore.ListAsync("alice", JobState.Succeeded, 2, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<JobSnapshot>>([snapshot]));
        legacyStore.GetAsync("alice", submitted.JobId, Arg.Any<CancellationToken>()).Returns(snapshot);
        legacyStore.GetAttemptsAsync("alice", submitted.JobId, Arg.Any<CancellationToken>()).Returns(attempts);
        await using var legacy = await DashboardTestHost.CreateAsync(storeOverride: legacyStore);
        legacy.Login();
        current.Login();
        foreach (var suffix in new[] { "?state=Succeeded&take=1", $"/{submitted.JobId}", $"/{submitted.JobId}/attempts" })
        {
            var uri = "/task-center/api/jobs" + suffix;
            Assert.Equal(await current.Client.GetStringAsync(uri), await legacy.Client.GetStringAsync(uri));
        }
    }

    private sealed class QueryRecorder : DbCommandInterceptor
    {
        public List<string> Selects { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Selects.Add(command.CommandText);
            }
            return ValueTask.FromResult(result);
        }
    }
}
