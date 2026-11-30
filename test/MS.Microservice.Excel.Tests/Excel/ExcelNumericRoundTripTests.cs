using System.Data;
using MS.Microservice.Infrastructure.Utils;
using MS.Microservice.Infrastructure.Utils.Excel;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Xunit;

namespace MS.Microservice.Excel.Tests;

public sealed class ExcelNumericRoundTripTests
{
    [Theory]
    [InlineData("model")]
    [InlineData("table")]
    [InlineData("template.xlsx")]
    [InlineData("template.xls")]
    public void ExportPreservesExactNumbersAndKeepsOrdinaryCellsNumeric(string source)
    {
        NumberRow[] rows =
        [
            new() { Id = 42, Amount = 12.34m },
            new() { Id = 9007199254740993, Amount = 123456789012345.67m },
            new() { Id = 9007199254740992, Amount = 0.0000000000000000000000000001m },
            new() { Id = 999999999999999000, Amount = -123456789012345.67m },
            new() { Id = long.MaxValue, Amount = decimal.MaxValue },
            new() { Id = long.MinValue, Amount = decimal.MinValue }
        ];
        using var output = new MemoryStream();
        if (source == "model")
        {
            new ExcelHelper().Export(rows, "Data", output);
        }
        else if (source == "table")
        {
            using var table = new DataTable();
            table.Columns.Add("Id", typeof(long));
            table.Columns.Add("Amount", typeof(decimal));
            foreach (var row in rows)
            {
                table.Rows.Add(row.Id, row.Amount);
            }
            new ExcelHelper().Export(table, "Data", output);
        }
        else
        {
            using IWorkbook template = source == "template.xls" ? new HSSFWorkbook() : new XSSFWorkbook();
            var sheet = template.CreateSheet("Data");
            var header = sheet.CreateRow(0);
            header.CreateCell(0).SetCellValue("Id");
            header.CreateCell(1).SetCellValue("Amount");
            new DynamicExcelBuilder<NumberRow>(template, sheet, rows)
                .InitInsertRow(0, 1).InsertCellValue(1).Write(output);
        }

        output.Position = 0;
        var helper = new ExcelHelper().InitSheetName("Data").InitStartReadRowIndex(0, 1);
        try
        {
            var report = helper.ImportWithReport<NumberRow>(source == "template.xls" ? "rows.xls" : "rows.xlsx", output);
            Assert.Empty(report.Errors);
            var writtenRows = report.Rows.Where(row => row.RowNumber >= 2 && row.RowNumber < 2 + rows.Length);
            Assert.Equal(rows.Select(row => (row.Id, row.Amount)), writtenRows.Select(row => (row.Value.Id, row.Value.Amount)));
            var sheet = helper.Workbook!.GetSheet("Data");
            Assert.All(sheet.GetRow(1).Cells, cell => Assert.Equal(CellType.Numeric, cell.CellType));
            Assert.All(sheet.GetRow(2).Cells, cell => Assert.Equal(CellType.String, cell.CellType));
            Assert.Equal(CellType.Numeric, sheet.GetRow(3).GetCell(1).CellType);
        }
        finally
        {
            helper.Workbook?.Dispose();
        }
    }

    private sealed class NumberRow
    {
        [ExcelColumn("Id")]
        public long Id { get; set; }

        [ExcelColumn("Amount")]
        public decimal Amount { get; set; }
    }
}
