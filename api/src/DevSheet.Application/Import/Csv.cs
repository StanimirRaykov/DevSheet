using System.Text;

namespace DevSheet.Application.Import;

/// <summary>
/// A small RFC 4180 reader: commas, quoted fields with "" for a quote, line breaks inside quotes, CRLF or LF, and a
/// leading byte order mark. Rows are lists of raw field text; nothing is trimmed here.
/// </summary>
public static class Csv
{
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var i = text.Length > 0 && text[0] == '﻿' ? 1 : 0;

        void EndField() { row.Add(field.ToString()); field.Clear(); }
        void EndRow()
        {
            EndField();
            // A blank line is not a row.
            if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
            row = new List<string>();
        }

        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && field.Length == 0) quoted = true;
            else if (c == ',') EndField();
            else if (c == '\r') { if (i + 1 < text.Length && text[i + 1] == '\n') i++; EndRow(); }
            else if (c == '\n') EndRow();
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }

    /// <summary>
    /// Rows as header -> value maps, headers matched case-insensitively and trimmed. Some exports put notes above the
    /// header, so the header is the first row that has <paramref name="mustHave"/>; nothing before it is read.
    /// </summary>
    public static List<Dictionary<string, string>> Records(string text, string mustHave)
    {
        var rows = Parse(text);
        var start = rows.FindIndex(r => r.Any(h => h.Trim().Equals(mustHave, StringComparison.OrdinalIgnoreCase)));
        if (start < 0) return [];
        var header = rows[start].Select(h => h.Trim()).ToList();
        return rows.Skip(start + 1).Select(r =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < header.Count && c < r.Count; c++) map.TryAdd(header[c], r[c].Trim());
            return map;
        }).ToList();
    }
}
