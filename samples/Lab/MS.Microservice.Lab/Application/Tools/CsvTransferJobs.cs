using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Infrastructure.Utils;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Tasks;

namespace MS.Microservice.Lab.Application.Tools;

[JobContract<CsvImportPayload>("csv.import", 1)]
internal static partial class CsvImportContract;

[JobContract<CsvExportPayload>("csv.export", 1)]
internal static partial class CsvExportContract;

internal sealed record CsvImportPayload(string Owner, string FileKey);
internal sealed record CsvExportPayload(Guid ImportJobId);

internal static class CsvTransfer
{
    internal const string Queue = "csv-transfer";
    internal const string DatabaseName = "data-transfer.db";
    internal const int BatchSize = 128;
    internal const int MaximumRows = 20_000;
    internal const int MaximumNameLength = 128;
    internal static readonly string[] Header = ["编号", "名称", "数量", "单价"];
    internal static readonly CsvOptions Format = new() { MaxColumns = 16, MaxRecordChars = 1024 };
}

internal sealed class CsvImportJob(DemoFileStore files, LabCsvDatabase database, CsvTransferFiles output)
    : IJobHandler<CsvImportPayload>
{
    public async Task<string?> ExecuteAsync(CsvImportPayload payload, JobExecutionContext context, CancellationToken cancellationToken)
    {
        if (TaskCenterDemo.Scope(payload.Owner) != context.Scope)
        {
            throw new InvalidOperationException("The import payload belongs to another scope.");
        }

        var storage = files.ForOwner(payload.Owner);
        var metadata = await storage.GetMetadataAsync(payload.FileKey, cancellationToken);
        if (metadata is null || metadata.Length > ToolDemoFiles.MaximumFileBytes)
        {
            throw new InvalidDataException("CSV 文件已删除或超过大小限制。");
        }

        await using var input = await storage.OpenReadAsync(payload.FileKey, cancellationToken);
        return await output.WriteAsync(database, context, ImportRowsAsync(input, context, cancellationToken), cancellationToken);
    }

    private async IAsyncEnumerable<IReadOnlyList<string?>> ImportRowsAsync(Stream source, JobExecutionContext context,
        [EnumeratorCancellation] CancellationToken token)
    {
        await using var sourceRows = CsvHelper.ReadAsync(source, CsvTransfer.Format, token).GetAsyncEnumerator(token);
        if (!await sourceRows.MoveNextAsync() || !sourceRows.Current.Fields.SequenceEqual(CsvTransfer.Header))
        {
            throw new InvalidDataException("CSV 表头须依次为编号、名称、数量、单价。");
        }

        yield return new[] { "记录号", "列号", "错误码" };
        var batch = new List<CsvRow>(CsvTransfer.BatchSize);
        var written = 0;
        var rejected = 0;
        while (await sourceRows.MoveNextAsync())
        {
            var row = sourceRows.Current;
            if (row.RowNumber > CsvTransfer.MaximumRows + 1)
            {
                throw new InvalidDataException($"CSV 最多接受 {CsvTransfer.MaximumRows} 条商品记录。");
            }

            batch.Add(row);
            if (batch.Count == CsvTransfer.BatchSize)
            {
                foreach (var error in await CommitBatchAsync())
                {
                    yield return error;
                }
            }
        }

        if (batch.Count > 0)
        {
            foreach (var error in await CommitBatchAsync())
            {
                yield return error;
            }
        }

        async Task<List<string?[]>> CommitBatchAsync()
        {
            token.ThrowIfCancellationRequested();
            var errors = new List<string?[]>();
            foreach (var row in batch)
            {
                var (product, column, error) = ReadProduct(row, context);
                if (product is not null)
                {
                    database.ImportedRows.Add(product);
                    written++;
                }
                else
                {
                    errors.Add([row.RowNumber.ToString(CultureInfo.InvariantCulture),
                        column.ToString(CultureInfo.InvariantCulture), error]);
                    rejected++;
                }
            }

            var run = await database.ImportRuns.FindAsync([context.Scope, context.JobId], token);
            if (run is null)
            {
                run = new CsvImportRun { Scope = context.Scope, JobId = context.JobId };
                database.ImportRuns.Add(run);
            }

            run.Written = written;
            run.Rejected = rejected;
            await database.SaveChangesAsync(token);
            database.ChangeTracker.Clear();
            batch.Clear();
            await context.ReportProgressAsync((written + rejected) * 99 / CsvTransfer.MaximumRows, $"写入 {written}，拒绝 {rejected}");
            return errors;
        }
    }

    private static (ImportedCsvRow? Row, int Column, string? Error) ReadProduct(CsvRow row, JobExecutionContext context)
    {
        var fields = row.Fields;
        if (fields.Count != 4)
        {
            return (null, Math.Min(fields.Count + 1, 5), "column_count");
        }

        if (!int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id < 1)
        {
            return (null, 1, "product_id");
        }

        if (string.IsNullOrWhiteSpace(fields[1]) || fields[1].Length > CsvTransfer.MaximumNameLength)
        {
            return (null, 2, "name");
        }

        if (!int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity) || quantity < 0)
        {
            return (null, 3, "quantity");
        }

        if (!decimal.TryParse(fields[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price))
        {
            return (null, 4, "unit_price");
        }

        return (new ImportedCsvRow
        {
            Scope = context.Scope,
            JobId = context.JobId,
            RowNumber = row.RowNumber,
            ProductId = id,
            Name = fields[1],
            Quantity = quantity,
            UnitPrice = price
        }, 0, null);
    }
}

internal sealed class CsvExportJob(LabCsvDatabase database, CsvTransferFiles output) : IJobHandler<CsvExportPayload>
{
    public async Task<string?> ExecuteAsync(CsvExportPayload payload, JobExecutionContext context, CancellationToken cancellationToken)
        => await output.WriteAsync(database, context, ExportRowsAsync(payload, context, cancellationToken), cancellationToken);

    private async IAsyncEnumerable<IReadOnlyList<string?>> ExportRowsAsync(CsvExportPayload payload, JobExecutionContext context,
        [EnumeratorCancellation] CancellationToken token)
    {
        yield return CsvTransfer.Header;
        long after = 0;
        var written = 0;
        while (true)
        {
            var page = await database.ImportedRows.AsNoTracking()
                .Where(row => row.Scope == context.Scope && row.JobId == payload.ImportJobId && row.RowNumber > after)
                .OrderBy(row => row.RowNumber).Take(CsvTransfer.BatchSize).ToArrayAsync(token);
            foreach (var product in page)
            {
                yield return new[] { product.ProductId.ToString(CultureInfo.InvariantCulture), product.Name,
                    product.Quantity.ToString(CultureInfo.InvariantCulture), product.UnitPrice.ToString(CultureInfo.InvariantCulture) };
            }

            written += page.Length;
            await context.ReportProgressAsync(written * 99 / CsvTransfer.MaximumRows, $"导出 {written} 条");
            if (page.Length < CsvTransfer.BatchSize)
            {
                yield break;
            }

            after = page[^1].RowNumber;
        }
    }
}
