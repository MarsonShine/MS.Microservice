using MiniExcelLibs;

namespace MS.Microservice.Infrastructure.Utils;

/// <summary>
/// MiniExcel-based Excel helper using MiniExcel's built-in POCO mapping.
/// 支持通过 MiniExcelLibs.Attributes.ExcelColumnName 指定列名映射。
/// </summary>
public class MiniExcelHelper
{
    private string? _sheetName;
    private int _sheetIndex = 0;
    private int _titleRowIndex = 0;   // 标题行索引，从 0 开始
    private int _contentRowIndex = 1; // 首行数据索引，从 0 开始

    public MiniExcelHelper InitSheetIndex(int sheetIndex)
    {
        _sheetIndex = sheetIndex;
        _sheetName = null;
        return this;
    }

    public MiniExcelHelper InitSheetName(string sheetName)
    {
        _sheetName = sheetName ?? throw new ArgumentNullException(nameof(sheetName));
        return this;
    }

    /// <summary>
    /// 设置标题行和首行数据的索引，两者均从 0 开始。
    /// </summary>
    public MiniExcelHelper InitStartReadRowIndex(int titleRowIndex, int contentRowIndex)
    {
        _titleRowIndex = titleRowIndex;
        _contentRowIndex = contentRowIndex;
        return this;
    }

    // ---------------- Export ----------------
    public byte[] Export<T>(List<T> source, string sheetName)
    {
        using var ms = new MemoryStream();
        Export((IReadOnlyList<T>)source, sheetName, ms);
        return ms.ToArray();
    }

    public void Export<T>(IReadOnlyList<T> source, string sheetName, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (string.IsNullOrWhiteSpace(sheetName))
        {
            throw new ArgumentNullException(nameof(sheetName));
        }

        // MiniExcel 按属性名或 ExcelColumnName 特性写入列名。
        var sheets = new Dictionary<string, object> { [sheetName] = source };
        MiniExcel.SaveAs(destination, sheets);
    }

    // ---------------- Import ----------------
    public List<T> Import<T>(byte[] data) where T : class, new()
        => Import<T>(".xlsx", new MemoryStream(data));

    public List<T> Import<T>(string fileName, byte[] data) where T : class, new()
        => Import<T>(fileName, new MemoryStream(data));

    public List<T> Import<T>(string fileName, Stream stream) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (_titleRowIndex < 0 || _contentRowIndex < 0)
        {
            throw new InvalidOperationException("InitStartReadRowIndex 的 titleRowIndex 和 contentRowIndex 均不能为负数。");
        }

        stream = EnsureSeekable(stream);
        stream.Seek(0, SeekOrigin.Begin);

        // 优先按名称选择工作表，未指定名称时使用索引。
        string? name = _sheetName;
        if (string.IsNullOrEmpty(name) && _sheetIndex != 0)
        {
            var names = MiniExcel.GetSheetNames(stream).ToList();
            if (_sheetIndex < 0 || _sheetIndex >= names.Count)
            {
                throw new ArgumentOutOfRangeException("sheetIndex", _sheetIndex, "工作表索引超出范围。");
            }

            name = names[_sheetIndex];
            stream.Seek(0, SeekOrigin.Begin);
        }

        // 单元格地址的行号从 1 开始。
        var startCell = $"A{_titleRowIndex + 1}";

        // 按标题行映射到模型属性。
        var rows = MiniExcel.Query<T>(stream, sheetName: name, startCell: startCell);

        // 跳过标题行与首行数据之间的行。
        int extraSkip = Math.Max(_contentRowIndex - (_titleRowIndex + 1), 0);
        if (extraSkip > 0)
        {
            rows = rows.Skip(extraSkip);
        }

        return rows.ToList();
    }

    private static Stream EnsureSeekable(Stream stream)
    {
        if (stream.CanSeek)
        {
            return stream;
        }

        var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }
}
