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
/// longest table; a comma when two tie.</item>
/// <item>Fields may be quoted as RFC 4180 has it, with "" for a quote.</item>
/// <item>A bank may put lines above the table (BMO does), so the table is the
/// records from the first one after which every record has as many fields as
/// the last, and at least two. Blank lines are ignored.</item>
/// </list>
/// </summary>
public sealed class CsvTable
{
    private static readonly char[] Separators = { ',', ';', '\t' };

    private static readonly Encoding StrictUtf8 =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding Windows1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    private CsvTable(char separator, IReadOnlyList<CsvRecord> records)
    {
        Separator = separator;
        Records = records;
    }

    public char Separator { get; }

    /// <summary>The table's records, a header included. Each has
    /// <see cref="ColumnCount"/> fields.</summary>
    public IReadOnlyList<CsvRecord> Records { get; }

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

        foreach (var separator in Separators)
        {
            var table = TableOf(Parse(text, separator));

            if (table.Count > 0 && (best is null || table.Count > best.Records.Count))
            {
                best = new CsvTable(separator, table);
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
        return text.TrimStart('﻿');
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

    private static List<CsvRecord> TableOf(List<CsvRecord> records)
    {
        if (records.Count == 0 || records[^1].Fields.Count < 2)
        {
            return new List<CsvRecord>();
        }

        var width = records[^1].Fields.Count;
        var start = records.Count - 1;

        while (start > 0 && records[start - 1].Fields.Count == width)
        {
            start--;
        }

        return records.GetRange(start, records.Count - start);
    }
}
