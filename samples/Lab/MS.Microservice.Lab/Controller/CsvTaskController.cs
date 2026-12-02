using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Core.IO;
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Lab.Infrastructure.Labs;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Tasks;

namespace MS.Microservice.Lab.Controller;

public sealed record CsvImportRequest([Required] string FileKey, Guid? JobId = null);
public sealed record CsvExportRequest(Guid ImportJobId, Guid? JobId = null);
public sealed record CsvImportSummary(int Written, int Rejected);

[LabOnly, Authorize]
[Route("api/lab/tools/tasks/csv")]
[Tags("工具示例：后台 CSV")]
public sealed class CsvTaskController(ToolDemoFiles files, IJobStore jobs, LabCsvDatabase database) : ToolDemoControllerBase(files)
{
    private CsvTransferFiles Results => HttpContext.RequestServices.GetRequiredService<CsvTransferFiles>();
    private string Scope => TaskCenterDemo.Scope(Owner);

    /// <summary>提交已上传的商品 CSV，稍后从任务结果下载行级错误报告。</summary>
    [HttpPost("import")]
    [ProducesResponseType<DemoJob>(202)]
    [ProducesResponseType(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Import(CsvImportRequest request)
    {
        await Results.EnsureAvailableAsync(Token);
        StoredFileKey.Validate(request.FileKey);
        if (!request.FileKey.EndsWith(".csv", StringComparison.Ordinal))
        {
            throw new ArgumentException("请选择已上传的 CSV 文件。");
        }

        var payload = new CsvImportPayload(Owner, request.FileKey);
        var submission = JobSubmission.Create(request.JobId ?? Guid.NewGuid(), Scope, CsvTransfer.Import, 1, payload,
            CsvTransfer.Queue, maximumAttempts: 1);
        if (await jobs.GetAsync(Scope, submission.JobId, Token) is null)
        {
            var storage = HttpContext.RequestServices.GetRequiredService<DemoFileStore>().ForOwner(Owner);
            var metadata = await storage.GetMetadataAsync(request.FileKey, Token);
            if (metadata is null)
            {
                return NotFound();
            }

            if (metadata.Length > ToolDemoFiles.MaximumFileBytes)
            {
                throw new ToolUploadException(413, "商品 CSV 最多 20 MiB。");
            }
        }

        return await SubmitAsync(submission);
    }

    /// <summary>导出同一用户下某次成功导入所写入的商品。</summary>
    [HttpPost("export")]
    [ProducesResponseType<DemoJob>(202)]
    [ProducesResponseType(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Export(CsvExportRequest request)
    {
        await Results.EnsureAvailableAsync(Token);
        if (request.ImportJobId == Guid.Empty)
        {
            throw new ArgumentException("请选择已完成的导入任务。");
        }

        var submission = JobSubmission.Create(request.JobId ?? Guid.NewGuid(), Scope, CsvTransfer.Export, 1,
            new CsvExportPayload(request.ImportJobId), CsvTransfer.Queue);
        if (await jobs.GetAsync(Scope, submission.JobId, Token) is null)
        {
            var source = await jobs.GetAsync(Scope, request.ImportJobId, Token);
            if (source is not { HandlerName: CsvTransfer.Import })
            {
                return NotFound();
            }

            if (source.State != JobState.Succeeded)
            {
                return Conflict(new ProblemDetails { Status = 409, Detail = "导入成功后才能导出这一批商品。" });
            }
        }

        return await SubmitAsync(submission);
    }

    /// <summary>返回已提交批次的数量，失败和取消后也可查询。</summary>
    [HttpGet("{jobId:guid}/import-summary")]
    [ProducesResponseType<CsvImportSummary>(200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> ImportSummary(Guid jobId)
    {
        await Results.EnsureAvailableAsync(Token);
        var scope = Scope;
        if (await jobs.GetAsync(scope, jobId, Token) is not { HandlerName: CsvTransfer.Import })
        {
            return NotFound();
        }

        var run = await database.ImportRuns.AsNoTracking().SingleOrDefaultAsync(item => item.Scope == scope && item.JobId == jobId, Token);
        return Ok(new CsvImportSummary(run?.Written ?? 0, run?.Rejected ?? 0));
    }

    /// <summary>下载自己已成功的导入报告或导出文件。</summary>
    [HttpGet("{jobId:guid}/result"), Produces("text/csv")]
    [ProducesResponseType<FileStreamResult>(200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Result(Guid jobId)
    {
        await Results.EnsureAvailableAsync(Token);
        var scope = Scope;
        var job = await jobs.GetAsync(scope, jobId, Token);
        if (job is not { State: JobState.Succeeded, HandlerName: CsvTransfer.Import or CsvTransfer.Export }
            || job.ResultReference != CsvTransferFiles.ResultUrl(jobId))
        {
            return NotFound();
        }

        var artifact = await database.Artifacts.AsNoTracking().SingleOrDefaultAsync(item => item.Scope == scope
            && item.JobId == jobId && item.Attempt == job.AttemptCount, Token);
        if (artifact is null)
        {
            return NotFound();
        }

        try
        {
            var stream = await Results.OpenAsync(artifact, Token);
            return File(stream, "text/csv; charset=utf-8", job.HandlerName == CsvTransfer.Import ? "import-errors.csv" : "products.csv");
        }
        catch (FileNotFoundException)
        {
            return NotFound();
        }
    }

    private async Task<IActionResult> SubmitAsync(JobSubmission submission)
    {
        try
        {
            var job = await jobs.SubmitAsync(submission, Token);
            return Accepted($"/api/lab/tools/tasks/{job.JobId}", TaskToolsController.Describe(job));
        }
        catch (JobSubmissionConflictException error)
        {
            return Conflict(new ProblemDetails { Status = 409, Detail = error.Message });
        }
    }
}
