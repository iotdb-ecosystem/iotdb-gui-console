namespace Iotdb.Gui.Console;

public sealed record QueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> ColumnTypes,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows)
{
    public int RowCount => Rows.Count;
}
