using System.Text;

namespace AlgoTrace.Prototype.TestSupport;

// rfc 4180 reader: separator ',', quotes doubled inside quoted cells, records end with lf
public static class Csv
{
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var cellStarted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                {
                    cell.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }

                continue;
            }

            switch (c)
            {
                case '"' when !cellStarted:
                    quoted = true;
                    cellStarted = true;
                    break;
                case '"':
                    throw new InvalidDataException($"csv: quote inside an unquoted cell at {i}");
                case ',':
                    row.Add(cell.ToString());
                    cell.Clear();
                    cellStarted = false;
                    break;
                case '\n':
                    row.Add(cell.ToString());
                    rows.Add(row);
                    row = [];
                    cell.Clear();
                    cellStarted = false;
                    break;
                default:
                    cell.Append(c);
                    cellStarted = true;
                    break;
            }
        }

        if (quoted)
        {
            throw new InvalidDataException("csv: unterminated quoted cell");
        }

        if (cellStarted || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
