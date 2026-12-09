namespace Tokenmetry.Cli.Output;

/// <summary>极简定宽表格：列宽按内容取最大，超长文本按 last-wins 不截断（v1 由调用方保证列短）。</summary>
public sealed class TableWriter(TextWriter output)
{
    private readonly List<string[]> _rows = [];

    public void Add(params string[] cells) => _rows.Add(cells);

    public void Flush()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        var columns = _rows.Max(row => row.Length);
        var widths = new int[columns];
        foreach (var row in _rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                widths[i] = Math.Max(widths[i], row[i].Length);
            }
        }

        foreach (var row in _rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                output.Write(i == row.Length - 1 ? row[i] : row[i].PadRight(widths[i] + 2));
            }

            output.WriteLine();
        }
    }
}
