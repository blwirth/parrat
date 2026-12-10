namespace Parrat.Core.Helpers;

/// <summary>
/// Separates message headers (MSH) that do not start on a line of their own.
/// When files that do not end with a line break are joined, each message's
/// header runs on from the last segment of the message before it:
///
///   OBX|4|TX|22637-3^Final Diagnosis^LN|1|...|F|||20251201^ABC
///   OBX|5|TX|22637-3^Final Diagnosis^LN|1|...|F|||20251201^ABCMSH|^~\&amp;|LAB|...
///
/// Every reader that decides where messages start splits lines here first, so
/// loading, counting, validating and splitting a file all find the same messages.
/// </summary>
public static class Hl7HeaderSplitter
{
    /// <summary>
    /// Yields the lines with each one split before every message header that
    /// does not start it. Lines without such a header pass through unchanged.
    /// </summary>
    public static IEnumerable<string> SplitLines(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (FindRunOnHeader(line, FirstContentIndex(line) + 1) < 0)
            {
                yield return line;
                continue;
            }

            foreach (var piece in SplitLine(line))
                yield return piece;
        }
    }

    /// <summary>
    /// Splits one line before every message header that does not start it.
    /// A piece holding only whitespace or byte order marks is dropped: a mark
    /// left between joined files is not content.
    /// </summary>
    public static List<string> SplitLine(string line)
    {
        var pieces = new List<string>();
        int start = 0;
        int at = FindRunOnHeader(line, FirstContentIndex(line) + 1);

        while (at >= 0)
        {
            AddPiece(pieces, line[start..at]);
            start = at;
            at = FindRunOnHeader(line, at + 1);
        }

        AddPiece(pieces, line[start..]);
        return pieces;
    }

    /// <summary>The number of message headers in the content, wherever they sit on a line.</summary>
    public static int CountMessages(string content)
    {
        int count = 0;
        var lines = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

        foreach (var line in SplitLines(lines))
        {
            if (line.AsSpan().Trim().StartsWith("MSH|".AsSpan(), StringComparison.Ordinal))
                count++;
        }

        return count;
    }

    /// <summary>
    /// The number of message headers in one line that the line does not start
    /// with, so the validator can say how many messages ran on.
    /// </summary>
    public static int CountRunOnHeaders(string line)
    {
        int count = 0;
        int at = FindRunOnHeader(line, FirstContentIndex(line) + 1);

        while (at >= 0)
        {
            count++;
            at = FindRunOnHeader(line, at + 1);
        }

        return count;
    }

    private static void AddPiece(List<string> pieces, string piece)
    {
        foreach (var c in piece)
        {
            if (!char.IsWhiteSpace(c) && c != '﻿')
            {
                pieces.Add(piece);
                return;
            }
        }
    }

    private static int FirstContentIndex(string line)
    {
        int i = 0;
        while (i < line.Length && char.IsWhiteSpace(line[i]))
            i++;
        return i;
    }

    private static int FindRunOnHeader(string line, int from)
    {
        while (from < line.Length)
        {
            int at = line.IndexOf("MSH|", from, StringComparison.Ordinal);
            if (at < 0) return -1;
            if (IsHeaderAt(line, at)) return at;
            from = at + 1;
        }

        return -1;
    }

    /// <summary>
    /// True when a header starts at <paramref name="at"/>: "MSH|", then the
    /// encoding characters (four, or five from v2.7 with the truncation
    /// character), then "|". Encoding characters are punctuation such as ^~\&amp;,
    /// so text that merely contains "MSH|" is not mistaken for a header.
    /// </summary>
    private static bool IsHeaderAt(string line, int at)
    {
        int encodingStart = at + 4;

        for (int length = 1; length <= 5; length++)
        {
            int index = encodingStart + length - 1;
            if (index >= line.Length) return false;

            char c = line[index];
            if (c == '|') return false;
            if (char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)) return false;

            if (length >= 4 && index + 1 < line.Length && line[index + 1] == '|')
                return true;
        }

        return false;
    }
}
