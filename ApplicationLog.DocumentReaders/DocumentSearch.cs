using ClosedXML.Excel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Applications;

internal static class DocumentSearch
{
    internal static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".txt" or ".md" or ".csv" or ".log" or ".docx" or ".xlsx" or ".pdf";

    internal static IEnumerable<string> Lines(Library library, string path)
    {
        using FileStream stream = library.Open(path);
        foreach (string line in Lines(stream, path))
            yield return line;
    }

    private static IEnumerable<string> Lines(FileStream stream, string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".pdf":
                using (PdfDocument pdf = PdfDocument.Open(stream))
                    foreach (UglyToad.PdfPig.Content.Page page in pdf.GetPages())
                        yield return ContentOrderTextExtractor.GetText(page);
                break;
            case ".xlsx":
                using (XLWorkbook workbook = new(stream))
                    foreach (IXLWorksheet sheet in workbook.Worksheets)
                    {
                        yield return sheet.Name;
                        foreach (IXLCell cell in sheet.CellsUsed())
                            yield return cell.HasFormula ? cell.CachedValue.ToString() : cell.GetFormattedString();
                    }
                break;
            case ".docx":
                foreach (WordBlock block in PreviewReader.Read(stream, ".docx").Word!)
                {
                    IEnumerable<WordParagraph> paragraphs = block is WordTable table
                        ? table.Rows.SelectMany(row => row).SelectMany(cell => cell)
                        : [(WordParagraph)block];
                    foreach (WordParagraph paragraph in paragraphs)
                        yield return string.Concat(paragraph.Runs.Select(run => run.Text));
                }
                break;
            default:
                using (StreamReader reader = new(stream))
                    while (reader.ReadLine() is string line)
                        yield return line;
                break;
        }
    }

    internal static bool Contains(Library library, string path, string query, CancellationToken token)
    {
        if (!Supports(path))
            return false;

        bool matched = false;
        try
        {
            token.ThrowIfCancellationRequested();
            using FileStream stream = library.Open(path);
            FileInfo file = new(stream.Name);
            long length = stream.Length;
            DateTime modified = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            string[]? cached = DocumentTextCache.Get(stream.Name, length, modified);
            if (cached is not null)
            {
                foreach (string line in cached)
                {
                    token.ThrowIfCancellationRequested();
                    if (line.Contains(query, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                return false;
            }

            List<string>? lines = new();
            long size = 128 + 2L * stream.Name.Length;
            foreach (string line in Lines(stream, path))
            {
                token.ThrowIfCancellationRequested();
                matched = matched || line.Contains(query, StringComparison.OrdinalIgnoreCase);
                size += 40 + 2L * line.Length;
                if (size > DocumentTextCache.MaxDocumentBytes)
                    lines = null;
                lines?.Add(line);
                if (matched && lines is null)
                    return true;
            }

            token.ThrowIfCancellationRequested();
            if (lines is not null && file.Exists && length == file.Length && modified == file.LastWriteTimeUtc)
                DocumentTextCache.Store(file.FullName, length, modified, lines.ToArray(), size);

            return matched;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            // Keep a match found before a later part of the document failed to read.
            return matched;
        }
    }

    internal static IEnumerable<(string Text, bool Match)> Highlight(string text, string query)
    {
        int start = 0;
        int match;
        while (query.Length > 0 && (match = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            if (start < match)
                yield return (text[start..match], false);
            yield return (text.Substring(match, query.Length), true);
            start = match + query.Length;
        }
        if (start < text.Length)
            yield return (text[start..], false);
    }
}