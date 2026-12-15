using MS.Microservice.Infrastructure.Utils;
using Xunit;

namespace MS.Microservice.Excel.Tests;

public sealed class MiniExcelHelperTests
{
    [Fact]
    public void ImportReportsInvalidRowAndSheetSettings()
    {
        var helper = new MiniExcelHelper();
        var data = helper.Export(new List<Row> { new() }, "test");
        var invalidRows = helper.InitStartReadRowIndex(-1, 1);
        var error = Assert.Throws<InvalidOperationException>(() => invalidRows.Import<Row>(data));
        Assert.Contains("不能为负数", error.Message);

        var invalidSheet = helper.InitStartReadRowIndex(0, 1).InitSheetIndex(1);
        var sheet = Assert.Throws<ArgumentOutOfRangeException>("sheetIndex", () => invalidSheet.Import<Row>(data));
        Assert.Contains("超出范围", sheet.Message);
    }

    public class Row
    {
        public string Name { get; set; } = "test";
    }
}
