using System.Text;

namespace BillsMinimalApi.Importing;

/// <summary>One record of a CSV file: its fields, trimmed, and the line it
/// starts on, counted from 1, for the preview's "Couldn't read" list.</summary>
public sealed record CsvRecord(int Line, IReadOnlyList<string> Fields);

/// <summary>
/// The table in a bank's CSV export.
/// <list type="bullet">
/// <item>Text is UTF-8, with or without a byte-order mark, or else Windows-1252,
/// which is how French accents often arrive.</item>
/// <item>The separator is whichever of comma, semicolon and tab gives the
/// table with the most records less the lines set aside; a comma when two
/// tie.</item>
/// <item>Fields may be quoted as RFC 4180 has it, with "" for a quote.</item>
/// <item>A bank may put lines above the table (BMO does). The table's width is
/// the field count of the longest run of consecutive records with the same
/// count, of at least two fields; the later run wins a tie. The table starts at
/// the first run of that width with at least two records (or at the longest run
/// when it has one), and lines above it are ignored. After that, a record of
/// another width is not part of the table: it is set aside, and reading carries
/// on. Blank lines are ignored.</item>
/// </list>
/// </summary>
public sealed class CsvTable
{
    private static readonly char[] Separators = { ',', ';', '\t' };

    private static readonly Encoding StrictUtf8 =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding Windows1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    private CsvTable(char separator, IReadOnlyList<CsvRecord> records, IReadOnlyList<int> setAside)
    {
        Separator = separator;
        Records = records;
        SetAside = setAside;
    }

    public char Separator { get; }

    /// <summary>The table's records, a header included. Each has
    /// <see cref="ColumnCount"/> fields.</summary>
    public IReadOnlyList<CsvRecord> Records { get; }

    /// <summary>The lines inside the table with a different number of fields,
    /// which the preview lists under "Couldn't read".</summary>
    public IReadOnlyList<int> SetAside { get; }

    public int ColumnCount => Records[0].Fields.Count;

    /// <summary>The table in a file, or null when there is none: empty, not
    /// text, or no run of lines with at least two fields.</summary>
    public static CsvTable? Read(byte[] bytes)
    {
        if (Decode(bytes) is not { } text)
        {
            return null;
        }

        CsvTable? best = null;
        var bestScore = 0;

        foreach (var separator in Separators)
        {
            var (records, setAside) = TableOf(Parse(text, separator));
            var score = records.Count - setAside.Count;

            if (records.Count > 0 && (best is null || score > bestScore))
            {
                best = new CsvTable(separator, records, setAside);
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>The file as text, or null for an empty file or one holding a
    /// NUL byte, which is not text.</summary>
    public static string? Decode(byte[] bytes)
    {
        if (bytes.Length == 0 || Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return null;
        }

        string text;

        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Windows1252.GetString(bytes);
        }

        // A byte-order mark decodes as U+FEFF at the start.
        return text.TrimStart('\uFEFF');
    }

    private static List<CsvRecord> Parse(string text, char separator)
    {
        var records = new List<CsvRecord>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;

        // Something other than leading spaces has been seen in this field, so
        // a quote is no longer the start of a quoted field.
        var started = false;
        var line = 1;
        var recordLine = 1;

        void EndField()
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            started = false;
        }

        void EndRecord()
        {
            EndField();

            // A blank line reads as one empty field, and is not a record.
            if (fields.Count > 1 || fields[0].Length > 0)
            {
                records.Add(new CsvRecord(recordLine, fields.ToArray()));
            }

            fields.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var crlf = c == '\r' && i + 1 < text.Length && text[i + 1] == '\n';

            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else if (c is '\r' or '\n')
                {
                    // A line break inside quotes belongs to the field.
                    if (crlf)
                    {
                        i++;
                    }

                    field.Append('\n');
                    line++;
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            if (c == '"' && !started)
            {
                field.Clear();
                quoted = true;
                started = true;
            }
            else if (c == separator)
            {
                EndField();
            }
            else if (c is '\r' or '\n')
            {
                if (crlf)
                {
                    i++;
                }

                EndRecord();
                line++;
                recordLine = line;
            }
            else
            {
                field.Append(c);

                if (!char.IsWhiteSpace(c))
                {
                    started = true;
                }
            }
        }

        if (started || field.Length > 0 || fields.Count > 0)
        {
            EndRecord();
        }

        return records;
    }

    private static (List<CsvRecord> Records, List<int> SetAside) TableOf(List<CsvRecord> records)
    {
        var runs = new List<(int Start, int Length, int Width)>();

        for (var i = 0; i < records.Count; i++)
        {
            var width = records[i].Fields.Count;

            if (runs.Count > 0 && runs[^1].Width == width)
            {
                runs[^1] = runs[^1] with { Length = runs[^1].Length + 1 };
            }
            else
            {
                runs.Add((i, 1, width));
            }
        }

        // The longest run of at least two fields; the later one wins a tie.
        var longest = default((int Start, int Length, int Width)?);

        foreach (var run in runs)
        {
            if (run.Width >= 2 && (longest is null || run.Length >= longest.Value.Length))
            {
                longest = run;
            }
        }

        if (longest is not { } widest)
        {
            return (new List<CsvRecord>(), new List<int>());
        }

        var start = widest.Length >= 2
            ? runs.First(r => r.Width == widest.Width && r.Length >= 2).Start
            : widest.Start;

        var table = new List<CsvRecord>();
        var setAside = new List<int>();

        for (var i = start; i < records.Count; i++)
        {
            if (records[i].Fields.Count == widest.Width)
            {
                table.Add(records[i]);
            }
            else
            {
                setAside.Add(records[i].Line);
            }
        }

        return (table, setAside);
    }
}
