using System.Diagnostics;
using System.Globalization;
using System.Text;
using MS.Microservice.Infrastructure.Utils;
using MS.Microservice.Infrastructure.Utils.Excel;
using NPOI.XSSF.UserModel;

internal static class ColumnMappingCases
{
    private const int BatchSize = 10_000;
    private const string Header = "编号,名称,数量,单价";

    public static void Run(string format)
    {
        var one = Input(format, 1);
        var batch = Input(format, BatchSize);
        // Distinct closed reference types have independent column plans and the same four properties.
        Measure<object>("first import", format, one, 1);
        Measure<string>("first use of another DTO", format, one, 1);
        Measure<string>("cached DTO", format, one, 1);
        Measure<string>("cached DTO", format, batch, BatchSize);
    }

    private static void Measure<T>(string name, string format, byte[] input, int count)
    {
        using var stream = new MemoryStream(input, writable: false);
        var helper = new ExcelHelper().InitSheetIndex(0).InitStartReadRowIndex(0, 1);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var report = format == "csv"
                ? helper.ImportCsvWithReportAsync<Product<T>>(stream).GetAwaiter().GetResult()
                : helper.ImportWithReport<Product<T>>("products.xlsx", stream);
            var elapsed = Stopwatch.GetElapsedTime(started);
            var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            if (report.Errors.Count != 0 || report.Rows.Count != count ||
                report.Rows[^1].Value is not { Name: "产品", Quantity: 3, UnitPrice: 2.5m } last || last.Id != count)
            {
                throw new InvalidDataException("Unexpected product import result.");
            }
            Console.WriteLine($"{format} {name}, {count} row(s): {elapsed.TotalMilliseconds:F3} ms, {bytes} B");
        }
        finally
        {
            helper.Workbook?.Dispose();
        }
    }

    private static byte[] Input(string format, int count)
    {
        if (format == "csv")
        {
            var csv = new StringBuilder(Header).AppendLine();
            for (var index = 1; index <= count; index++)
            {
                csv.Append(index.ToString(CultureInfo.InvariantCulture)).AppendLine(",产品,3,2.5");
            }
            return Encoding.UTF8.GetBytes(csv.ToString());
        }

        using var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("Products");
        var header = sheet.CreateRow(0);
        var names = Header.Split(',');
        for (var index = 0; index < names.Length; index++)
        {
            header.CreateCell(index).SetCellValue(names[index]);
        }
        for (var index = 1; index <= count; index++)
        {
            var row = sheet.CreateRow(index);
            row.CreateCell(0).SetCellValue(index);
            row.CreateCell(1).SetCellValue("产品");
            row.CreateCell(2).SetCellValue(3);
            row.CreateCell(3).SetCellValue(2.5);
        }
        using var stream = new MemoryStream();
        workbook.Write(stream, leaveOpen: true);
        return stream.ToArray();
    }

    private sealed class Product<T>
    {
        [ExcelColumn("编号", Required = true)]
        public int Id
        {
            get; set;
        }
        [ExcelColumn("名称", Required = true)] public string Name { get; set; } = "";
        [ExcelColumn("数量", Required = true)]
        public int Quantity
        {
            get; set;
        }
        [ExcelColumn("单价", Required = true)]
        public decimal UnitPrice
        {
            get; set;
        }
    }
}
