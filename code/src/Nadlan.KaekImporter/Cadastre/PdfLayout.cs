using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Nadlan.KaekImporter.Cadastre;

// The extracts' text read by position (brief CodingAgent-KtimaRecordsV2-Fixes-2026-11-29.md §2.1, checked on Alon's real files of
// 26-27 Nov). In reading order their labels and values come out as separate blocks; by position every field pairs cleanly:
// a "segment" is a run of letters on one baseline with no wide gap, and a line is the segments within 3 pt of each other's
// baseline, left to right. Labels are matched whatever their accents, case or alphabet, and whatever spaces the text layer
// puts around dots, slashes, colons and dashes ("Α . Φ . Μ .:" = "Α.Φ.Μ.:", "Ημ / νία" = "Ημ/νία").

/// <summary>A line: segments within 3 pt of the first one's baseline, left to right. <see cref="Text"/> joins them with spaces.</summary>
public sealed class LayoutLine
{
    public LayoutLine(IEnumerable<PdfTextLine> segments)
    {
        Segments = segments.OrderBy(s => s.X).ToList();
        var sb = new StringBuilder();
        var starts = new List<int>();
        foreach (var s in Segments)
        {
            if (sb.Length > 0) sb.Append(' ');
            starts.Add(sb.Length);
            sb.Append(s.Text);
        }

        Text = sb.ToString();
        Starts = starts;
    }

    public IReadOnlyList<PdfTextLine> Segments { get; }
    public string Text { get; }

    /// <summary>Where each segment starts in <see cref="Text"/>.</summary>
    public IReadOnlyList<int> Starts { get; }

    public int Page => Segments[0].Page;
    public double Y => Segments.Max(s => s.Y);
    public double X => Segments[0].X;

    /// <summary>The segment holding the character at <paramref name="index"/> of <see cref="Text"/>.</summary>
    public PdfTextLine SegmentAt(int index)
    {
        var k = 0;
        while (k + 1 < Starts.Count && Starts[k + 1] <= index) k++;
        return Segments[k];
    }

    public override string ToString() => $"p{Page} y={Y:0.#} x={X:0.#} {Text}";
}

public static partial class PdfLayout
{
    /// <summary>Lines from segments: same page, baseline within <paramref name="tolerance"/> pt of the line's first (top) segment.</summary>
    public static List<LayoutLine> Lines(IEnumerable<PdfTextLine> segments, double tolerance = 3)
    {
        var lines = new List<LayoutLine>();
        var current = new List<PdfTextLine>();
        double top = 0;
        var page = -1;
        foreach (var s in segments.OrderBy(s => s.Page).ThenByDescending(s => s.Y).ThenBy(s => s.X))
        {
            if (current.Count > 0 && (s.Page != page || top - s.Y > tolerance))
            {
                lines.Add(new LayoutLine(current));
                current = new List<PdfTextLine>();
            }

            if (current.Count == 0)
            {
                top = s.Y;
                page = s.Page;
            }

            current.Add(s);
        }

        if (current.Count > 0) lines.Add(new LayoutLine(current));
        return lines;
    }

    private const double WatermarkPointSize = 30; // "ΕΝΗΜΕΡΩΤΙΚΟ ΥΛΙΚΟ" is drawn as 48 pt letters across the page

    /// <summary>
    /// The PDF's segments: letters on one baseline (within 1.5 pt) left to right, cut where the gap is wider than 6 pt (a new
    /// column or a value set apart from its label). The watermark letters are left out.
    /// </summary>
    public static IReadOnlyList<PdfTextLine> ReadSegments(byte[] pdf)
    {
        var segments = new List<PdfTextLine>();
        using var doc = PdfDocument.Open(pdf);
        foreach (var page in doc.GetPages())
        {
            var letters = page.Letters
                .Where(l => l.TextOrientation == TextOrientation.Horizontal && l.PointSize < WatermarkPointSize && l.Value.Length > 0)
                .OrderByDescending(l => l.StartBaseLine.Y).ToList();
            var rows = new List<List<Letter>>();
            foreach (var l in letters)
            {
                if (rows.Count > 0 && Math.Abs(rows[^1][0].StartBaseLine.Y - l.StartBaseLine.Y) <= 1.5) rows[^1].Add(l);
                else rows.Add(new List<Letter> { l });
            }

            foreach (var row in rows)
            {
                var sb = new StringBuilder();
                Letter? first = null;
                double? end = null;
                void Flush()
                {
                    var text = CadastreText.Clean(sb.ToString());
                    if (text.Length > 0 && first is not null)
                    {
                        segments.Add(new PdfTextLine(page.Number, Math.Round(first.StartBaseLine.Y, 1), Math.Round(first.StartBaseLine.X, 1), text));
                    }

                    sb.Clear();
                    first = null;
                    end = null;
                }

                foreach (var l in row.OrderBy(l => l.StartBaseLine.X))
                {
                    if (end is double e)
                    {
                        var gap = l.StartBaseLine.X - e;
                        if (gap > 6) Flush();
                        else if (gap > Math.Max(1.2, l.PointSize * 0.18) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                    }

                    if (first is null && string.IsNullOrWhiteSpace(l.Value)) continue;
                    first ??= l;
                    sb.Append(l.Value);
                    end = Math.Max(end ?? double.MinValue, l.EndBaseLine.X);
                }

                Flush();
            }
        }

        return segments;
    }

    /// <summary>The PDF's segments, or null when PdfPig can't open it (counted as a scan).</summary>
    public static IReadOnlyList<PdfTextLine>? TryReadSegments(byte[] pdf)
    {
        try
        {
            return ReadSegments(pdf);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("A PDF could not be opened: " + ex.Message);
            return null;
        }
    }

    // ---- labels ---------------------------------------------------------------------------------------------------------

    /// <summary>Text as labels are compared: accents off, upper case, Greek capitals that look Latin as Latin, single spaces and
    /// none next to . : / - ' (so "Α . Φ . Μ .:" = "Α.Φ.Μ.:"), with each character's index in the original.</summary>
    private static (string Flat, int[] Map) Tight(string text)
    {
        var chars = new List<(int Index, char Ch)>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            foreach (var ch in text[i].ToString().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                var f = CadastreText.Fold(char.ToUpperInvariant(ch));
                if (char.IsWhiteSpace(f) || f == ' ')
                {
                    if (chars.Count == 0 || chars[^1].Ch == ' ') continue;
                    f = ' ';
                }

                chars.Add((i, f));
            }
        }

        var kept = new List<(int Index, char Ch)>(chars.Count);
        for (var k = 0; k < chars.Count; k++)
        {
            if (chars[k].Ch == ' ' && (k + 1 == chars.Count || IsGlue(chars[k + 1].Ch) || (kept.Count > 0 && IsGlue(kept[^1].Ch)))) continue;
            kept.Add(chars[k]);
        }

        return (new string(kept.Select(c => c.Ch).ToArray()), kept.Select(c => c.Index).ToArray());
    }

    private static bool IsGlue(char c) => c is '.' or ':' or '/' or '-' or '\'' or '΄' or '’';

    /// <summary>The comparison key of a text or a label.</summary>
    public static string Key(string? text) => text is null ? "" : Tight(text).Flat;

    /// <summary>Every place <paramref name="label"/> occurs in <paramref name="text"/> from <paramref name="from"/> on, on word
    /// boundaries: (start, end) in the original text.</summary>
    public static IEnumerable<(int Start, int End)> FindAll(string text, string label, int from = 0)
    {
        var (flat, map) = Tight(text);
        var key = Key(label);
        if (key.Length == 0) yield break;
        var pos = 0;
        while ((pos = flat.IndexOf(key, pos, StringComparison.Ordinal)) >= 0)
        {
            var after = pos + key.Length;
            var okBefore = pos == 0 || !char.IsLetterOrDigit(key[0]) || !char.IsLetterOrDigit(flat[pos - 1]);
            var okAfter = after >= flat.Length || !char.IsLetterOrDigit(key[^1]) || !char.IsLetterOrDigit(flat[after]);
            if (okBefore && okAfter && map[pos] >= from) yield return (map[pos], map[after - 1] + 1);
            pos++;
        }
    }

    public static (int Start, int End)? Find(string text, string label, int from = 0) =>
        FindAll(text, label, from).Select(x => ((int, int)?)x).FirstOrDefault();

    /// <summary>The text starts with the label (nothing but spaces before it): where the label ends, else null.</summary>
    public static int? StartsWith(string text, string label) =>
        Find(text, label) is { } at && Key(text[..at.Start]).Length == 0 ? at.End : null;

    /// <summary>The whole text is one of <paramref name="options"/> (a heading), perhaps with a trailing colon.</summary>
    public static bool IsExactly(string text, params string[] options)
    {
        var k = Key(text).TrimEnd(':');
        return options.Any(o => Key(o) == k);
    }

    /// <summary>The next non-space character after <paramref name="end"/> is a colon.</summary>
    private static bool ColonAfter(string text, int end)
    {
        while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
        return end < text.Length && text[end] == ':';
    }

    /// <summary>
    /// The labels of a line: the first at its start, more after it - each of those followed by a colon or starting a segment of
    /// its own (so a label's word inside a value doesn't cut it). A label already found on the line isn't looked for again.
    /// </summary>
    public static List<(string Label, int Start, int End)> LabelsAt(string line, IReadOnlyList<string> labels, IReadOnlyList<int>? segmentStarts = null)
    {
        var found = new List<(string Label, int Start, int End)>();
        var ordered = labels.OrderByDescending(l => Key(l).Length).ToArray();
        foreach (var l in ordered)
        {
            if (StartsWith(line, l) is int end)
            {
                found.Add((l, Find(line, l)!.Value.Start, end));
                break;
            }
        }

        if (found.Count == 0) return found;
        var pos = found[0].End;
        while (pos < line.Length)
        {
            (string Label, int Start, int End)? next = null;
            foreach (var l in ordered)
            {
                if (found.Any(x => Key(x.Label) == Key(l))) continue;
                foreach (var at in FindAll(line, l, pos))
                {
                    if (!ColonAfter(line, at.End) && !(segmentStarts?.Contains(at.Start) ?? false)) continue;
                    if (next is null || at.Start < next.Value.Start) next = (l, at.Start, at.End);
                    break;
                }
            }

            if (next is null) break;
            found.Add(next.Value);
            pos = next.Value.End;
        }

        return found;
    }

    /// <summary>A label's value as written: without the colon, dashes or spaces around it.</summary>
    public static string Value(string raw) => CadastreText.Clean(raw.TrimStart(':', '-', ' ', '.', '·').TrimEnd(' ', ':'));

    // ---- dates and numbers ------------------------------------------------------------------------------------------------

    /// <summary>The first date in the text (d/m/yyyy or d-m-yyyy), or null.</summary>
    public static DateOnly? FirstDate(string? text) => text is not null && DateToken().Match(text) is { Success: true } m ? CadastreText.Date(m.Value) : null;

    [GeneratedRegex(@"\d{1,2}\s*[/-]\s*\d{1,2}\s*[/-]\s*\d{4}")]
    internal static partial Regex DateToken();
}

/// <summary>Label → value pairs read from lines (the extract's blocks).</summary>
public sealed record LayoutField(string Label, string Value, LayoutLine Line, double LabelX);

public static partial class LayoutFields
{
    /// <summary>
    /// The labelled values of a block of lines. A value-less label takes the next line when it is free (no labels, not
    /// structural) and set further right than the label (a value printed under its label); several value-less labels on one
    /// line share the next line's numbers in order (a table's header and its row). A label in <paramref name="continued"/>
    /// also takes the free lines that follow it closely and further right (a long remark wrapping under itself).
    /// </summary>
    /// <param name="used">Lines taken as a value or a continuation (filled in).</param>
    public static List<LayoutField> Read(IReadOnlyList<LayoutLine> lines, IReadOnlyList<string> labels, IReadOnlyCollection<string>? continued,
        Func<LayoutLine, bool> structural, HashSet<LayoutLine>? used = null)
    {
        used ??= new HashSet<LayoutLine>();
        var result = new List<LayoutField>();
        bool Free(LayoutLine l) => !used.Contains(l) && PdfLayout.LabelsAt(l.Text, labels, l.Starts).Count == 0 && !structural(l);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (used.Contains(line)) continue;
            var found = PdfLayout.LabelsAt(line.Text, labels, line.Starts);
            if (found.Count == 0) continue;
            var values = found.Select((x, k) => (x.Label, Value: PdfLayout.Value(line.Text[x.End..(k + 1 < found.Count ? found[k + 1].Start : line.Text.Length)]),
                X: line.SegmentAt(x.Start).X, From: line)).ToList();

            // Only a line whose labels are all empty looks at the next line ("ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ: ΕΜΒΑΔΟΝ: 1.234" has no title area: it is
            // empty, and the line under it is something else).
            var next = i + 1 < lines.Count ? lines[i + 1] : null;
            var empty = values.Where(v => v.Value.Length == 0).ToList();
            var nextFree = next is not null && empty.Count == values.Count && next.Page == line.Page && line.Y - next.Y <= 16 && Free(next);
            if (nextFree && empty.Count > 1)
            {
                var numbers = NumberToken().Matches(next!.Text).Select(m => m.Value).ToList();
                if (numbers.Count == empty.Count)
                {
                    values = values.Select(v => v.Value.Length == 0 ? v with { Value = numbers[empty.IndexOf(v)], From = next } : v).ToList();
                    used.Add(next);
                }
            }
            else if (nextFree && empty.Count == 1 && next!.X > empty[0].X + 20)
            {
                values = values.Select(v => v.Value.Length == 0 ? v with { Value = CadastreText.Clean(next.Text), From = next } : v).ToList();
                used.Add(next);
            }

            foreach (var (label, value, x, from) in values)
            {
                var v = value;
                if (continued?.Any(c => PdfLayout.Key(c) == PdfLayout.Key(label)) == true && v.Length > 0)
                {
                    var previous = from;
                    for (var j = IndexOf(lines, previous) + 1; j < lines.Count; j++)
                    {
                        var c = lines[j];
                        if (c.Page != previous.Page || previous.Y - c.Y > 13 || c.X <= x + 20 || !Free(c)) break;
                        v += " " + CadastreText.Clean(c.Text);
                        used.Add(c);
                        previous = c;
                    }
                }

                if (v.Length > 0) result.Add(new LayoutField(label, CadastreText.Clean(v), line, x));
            }
        }

        return result;
    }

    private static int IndexOf(IReadOnlyList<LayoutLine> lines, LayoutLine line)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (ReferenceEquals(lines[i], line)) return i;
        }

        return -1;
    }

    public static string? Get(this IEnumerable<LayoutField> fields, params string[] labels) =>
        labels.Select(l => fields.FirstOrDefault(f => PdfLayout.Key(f.Label) == PdfLayout.Key(l))?.Value).FirstOrDefault(v => v is not null);

    public static IEnumerable<string> All(this IEnumerable<LayoutField> fields, params string[] labels) =>
        fields.Where(f => labels.Any(l => PdfLayout.Key(f.Label) == PdfLayout.Key(l))).Select(f => f.Value);

    [GeneratedRegex(@"\d[\d.]*(?:,\d+)?")]
    private static partial Regex NumberToken();
}
