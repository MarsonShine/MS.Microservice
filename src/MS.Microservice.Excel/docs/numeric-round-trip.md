# Excel 单元格如何保住编号和金额

订单号 `9007199254740993` 和 `9007199254740992` 原本会在导出后读成同一个值，导入报告的错误数仍为零。原因在写入端。NPOI 的数值单元格用 `double` 表示，前一个编号在传给单元格时已经丢失了最后一位。读入一个有效数值时，导入器没有原始编号可供比对。

| 模型中的值 | 原实现读回 | 当前单元格类型 | 当前读回 |
| --- | --- | --- | --- |
| `9007199254740993L` | `9007199254740992` | 文本 | `9007199254740993` |
| `123456789012345.67m` | `123456789012346` | 文本 | `123456789012345.67` |
| `12.34m` | `12.34` | 数值 | `12.34` |

## 两道精度检查各自解决什么问题

旧的模型导出和模板填充分别维护一份类型分支。以下是其中的两个写入调用。

```csharp
cell.SetCellValue(longValue);
cell.SetCellValue((double)decimalValue);
```

现在，模型、`DataTable` 和模板都经过 `ExcelHelper.SetCellValue`。15 位以内的整数直接写数值。更长的整数先将候选 `double` 转为 `Int128` 与原值比较，这一步能看出二进制舍入，也能安全比较 `long.MaxValue` 附近的值。例如，`999999999999999000L` 转成 `double` 后实际代表整数 `999999999999998976`，即使格式化后的十进制看起来一样，也必须写文本。

对于通过整数检查的长编号，以及所有 `decimal`，`SetExactNumber` 还会按导入器使用的 15 位有效数字格式检验往返。下面摘出决定单元格类型的条件。

```csharp
if (number.TryFormat(digits, out var length, ExcelNumericPrecision, CultureInfo.InvariantCulture)
    && decimal.TryParse(digits[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out var roundTrip)
    && roundTrip == value)
{
    cell.SetCellValue(number);
}
else
{
    cell.SetCellValue(value.ToString(CultureInfo.InvariantCulture));
}
```

因此普通金额仍可直接参与公式。精度超出数值单元格能力的金额以十进制文本传输，业务计算应在导入为 `decimal` 后进行。历史工作簿里已经舍入的编号只能从原始数据恢复。[写入与导入实现](../ExcelHelper.cs) · [模板写入](../DynamicExcelBuilder.cs)

回归用例将模型、`DataTable`、XLSX 模板和 XLS 模板写入流，再重新打开文件。它同时比较逐行读回值和实际单元格类型，覆盖相邻编号、正负极值、普通金额及 `10⁻²⁸`。[数值往返测试](../../../test/MS.Microservice.Excel.Tests/Excel/ExcelNumericRoundTripTests.cs)
