using System.Net;
using System.Net.Http.Json;
using System.Text;
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Search;
using MS.Microservice.Tasks;

namespace MS.Microservice.Lab.Tests.Tools;

[Collection("Tool demos")]
public sealed class TaskSearchCatalogApiTests
{
    private const string Search = "/api/lab/tools/search";
    private const string Files = "/api/lab/tools/files";

    [Fact]
    public async Task RebuildsPrivateResultsFromTheCatalogAfterLosingTheIndexDirectory()
    {
        var root = Directory.CreateTempSubdirectory("ms-search-catalog-");
        try
        {
            var catalogDirectory = Path.Combine(root.FullName, "catalog");
            var indexDirectory = Path.Combine(root.FullName, "indexes");
            var path = Path.Combine(catalogDirectory, TaskCenterDemo.SearchCatalogName);
            await LabSearchCatalog.InitializeAsync(path);
            var catalog = new LabSearchCatalog(path);
            var configuration = new Dictionary<string, string?>
            {
                ["ToolDemos:TaskCenterDirectory"] = Path.Combine(root.FullName, "tasks"),
                ["ToolDemos:StorageDirectory"] = Path.Combine(root.FullName, "files"),
                ["ToolDemos:SearchCatalogEnabled"] = "true",
                ["ToolDemos:SearchCatalogDirectory"] = catalogDirectory,
                ["ToolDemos:SearchIndexDirectory"] = indexDirectory
            };

            string oldCursor;
            DemoStoredFile appendix;
            using (var host = new ToolDemoTestHost(configuration, includeTaskCenter: true))
            {
                await Assert.ThrowsAsync<IOException>(() => LabSearchProjection.RebuildAsync(catalog,
                    Path.Combine(root.FullName, "incorrect-index-directory"), rollback: false));
                var report = await UploadAsync(host, "report.txt");
                appendix = await UploadAsync(host, "report-appendix.txt");
                var notes = await UploadAsync(host, "report-notes.txt");
                var aliceJobs = new[] { await IndexAsync(host, report, "report"), await IndexAsync(host, appendix, "appendix"),
                    await IndexAsync(host, notes, "notes") };
                foreach (var id in aliceJobs)
                {
                    await WaitForJobAsync(host, id);
                }

                ChangeUser(host, "bob");
                var bobsReport = await UploadAsync(host, "report.txt");
                await WaitForJobAsync(host, await IndexAsync(host, bobsReport, "report"));
                Assert.Single(await QueryAsync(host));

                ChangeUser(host, "alice");
                using var withdrawn = await host.Client.DeleteAsync($"{Files}/{report.Key}");
                Assert.Equal(HttpStatusCode.NoContent, withdrawn.StatusCode);
                using var unavailable = await host.Client.GetAsync(report.DownloadUrl);
                Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
                using var oldInput = await host.Client.PostAsJsonAsync("/api/lab/tools/tasks/documents/index", Request(report, "report"));
                Assert.Equal(HttpStatusCode.NotFound, oldInput.StatusCode);
                await WaitForCountAsync(host, 2);
                oldCursor = Assert.IsType<string>((await host.Client.GetFromJsonAsync<SearchResult>($"{Search}?query=report&limit=1"))!.NextCursor);
            }

            var lost = await catalog.GetStateAsync(CancellationToken.None);
            var lostDirectory = Path.Combine(indexDirectory, lost.Generation);
            Directory.Move(lostDirectory, lostDirectory + ".missing");
            using (var host = new ToolDemoTestHost(configuration, includeTaskCenter: true))
            {
                using var unavailable = await host.Client.GetAsync($"{Search}?query=report");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            }

            var restored = await LabSearchProjection.RebuildAsync(catalog, indexDirectory, rollback: false);
            Assert.NotEqual(lost.Generation, restored);
            using (var host = new ToolDemoTestHost(configuration, includeTaskCenter: true))
            {
                Assert.Equal(new[] { "appendix", "notes" }, (await QueryAsync(host)).Select(item => item.DocumentId));
                using var expired = await host.Client.GetAsync($"{Search}?query=report&limit=1&cursor={Uri.EscapeDataString(oldCursor)}");
                Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
                ChangeUser(host, "bob");
                Assert.Equal("report", Assert.Single(await QueryAsync(host)).DocumentId);
            }

            await LabSearchProjection.RebuildAsync(catalog, indexDirectory, rollback: false);
            using (var host = new ToolDemoTestHost(configuration, includeTaskCenter: true))
            {
                using var hidden = await host.Client.DeleteAsync($"{Search}/appendix?version=2");
                hidden.EnsureSuccessStatusCode();
                using var raw = await host.Client.GetAsync(appendix.DownloadUrl);
                Assert.Equal(HttpStatusCode.OK, raw.StatusCode);
            }

            Assert.Equal(restored, await LabSearchProjection.RebuildAsync(catalog, indexDirectory, rollback: true));
            using (var host = new ToolDemoTestHost(configuration, includeTaskCenter: true))
            {
                Assert.Equal("notes", Assert.Single(await QueryAsync(host)).DocumentId);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task<DemoStoredFile> UploadAsync(ToolDemoTestHost host, string name)
    {
        using var upload = new MultipartFormDataContent();
        upload.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("财务报告 revenue")), "File", name);
        using var response = await host.Client.PostAsync(Files, upload);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DemoStoredFile>())!;
    }

    private static IndexDocumentRequest Request(DemoStoredFile file, string documentId)
        => new()
        {
            FileKey = file.Key,
            DocumentId = documentId,
            FileName = file.OriginalFileName!
        };

    private static async Task<Guid> IndexAsync(ToolDemoTestHost host, DemoStoredFile file, string documentId)
    {
        using var response = await host.Client.PostAsJsonAsync("/api/lab/tools/tasks/documents/index", Request(file, documentId));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DemoJob>())!.JobId;
    }

    private static async Task WaitForJobAsync(ToolDemoTestHost host, Guid id)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var job = (await host.Client.GetFromJsonAsync<DemoJob>($"/api/lab/tools/tasks/{id}", deadline.Token))!;
            if (job.State is not (JobState.Running or JobState.Queued))
            {
                Assert.True(job.State == JobState.Succeeded, $"{job.State}: {job.ErrorCode}");
                return;
            }

            await Task.Delay(50, deadline.Token);
        }
    }

    private static async Task WaitForCountAsync(ToolDemoTestHost host, int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while ((await QueryAsync(host, deadline.Token)).Count != count)
        {
            await Task.Delay(50, deadline.Token);
        }
    }

    private static async Task<IReadOnlyList<SearchHit>> QueryAsync(ToolDemoTestHost host, CancellationToken token = default)
        => (await host.Client.GetFromJsonAsync<SearchResult>($"{Search}?query=report", token))!.Items;

    private static void ChangeUser(ToolDemoTestHost host, string owner)
    {
        host.Client.DefaultRequestHeaders.Remove("X-Test-User");
        host.Client.DefaultRequestHeaders.Add("X-Test-User", owner);
    }
}
