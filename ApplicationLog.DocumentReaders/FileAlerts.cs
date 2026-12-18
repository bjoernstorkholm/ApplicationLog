using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace Applications;

internal sealed class FileAlerts
{
    private readonly Dictionary<string, (long Length, DateTime Write, string? Tool)> _metadata = new();
    private static readonly Regex ToolName = new(
        @"\b(?:ChatGPT|OpenAI|AI[- ]generated|GPT[- ]?[345](?:\.\d+)?[a-z]?|(?:Microsoft|GitHub|M365) Copilot|Google Gemini|Anthropic Claude|Claude AI|Perplexity AI)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static HashSet<long> SharedMinutes(IEnumerable<FileSystemInfo> siblings) =>
        siblings.OfType<FileInfo>().GroupBy(file => file.LastWriteTime.Ticks / TimeSpan.TicksPerMinute)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet();

    internal string? For(Library library, FileSystemInfo item, HashSet<long> sharedMinutes)
    {
        if (item is not FileInfo file)
            return null;

        string? time = sharedMinutes.Contains(file.LastWriteTime.Ticks / TimeSpan.TicksPerMinute)
            ? "Other files in this folder share this modification minute." : null;
        string? tool = MetadataTool(library, file);
        if (tool is null)
            return time;

        string metadata = $"Document metadata mentions {tool}.";

        return time is null ? metadata : time + " " + metadata;
    }

    private string? MetadataTool(Library library, FileInfo file)
    {
        string extension = file.Extension.ToLowerInvariant();
        if (extension is not (".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pptx" or ".pptm" or
            ".odt" or ".ods" or ".odp" or ".pdf"))
            return null;

        try
        {
            long length = file.Length;
            DateTime write = file.LastWriteTimeUtc;
            lock (_metadata)
            {
                if (_metadata.TryGetValue(file.FullName, out (long Length, DateTime Write, string? Tool) saved) &&
                    saved.Length == length && saved.Write == write)
                    return saved.Tool;
            }

            using FileStream stream = library.Open(Path.GetRelativePath(library.Root, file.FullName));
            string? tool = extension == ".pdf" ? PdfTool(stream) : PackageTool(stream);
            lock (_metadata)
            {
                if (_metadata.Count >= 2048)
                    _metadata.Clear();
                _metadata[file.FullName] = (length, write, tool);
            }

            return tool;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            // Unreadable or malformed metadata must not prevent the folder from opening.
            return null;
        }
    }

    private static string? PdfTool(Stream stream)
    {
        using PdfDocument document = PdfDocument.Open(stream);
        string?[] fields = [document.Information.Author, document.Information.Creator,
            document.Information.Producer, document.Information.Subject, document.Information.Keywords];

        return fields.Select(MatchTool).FirstOrDefault(tool => tool is not null);
    }

    private static string? PackageTool(Stream stream)
    {
        using ZipArchive archive = new(stream, ZipArchiveMode.Read);
        foreach (ZipArchiveEntry part in archive.Entries)
        {
            string path = part.FullName;
            bool comments = path == "word/comments.xml" ||
                path.StartsWith("xl/comments", StringComparison.Ordinal) ||
                path.StartsWith("xl/threadedComments/", StringComparison.Ordinal) ||
                path.StartsWith("ppt/comments/", StringComparison.Ordinal) || path == "ppt/commentAuthors.xml";
            if ((!comments && path is not ("docProps/core.xml" or "docProps/app.xml" or "meta.xml")) ||
                !path.EndsWith(".xml", StringComparison.Ordinal) || part.Length > 2_000_000)
                continue;

            using Stream xml = part.Open();
            using XmlReader reader = XmlReader.Create(xml, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 2_000_000
            });
            XElement root = XElement.Load(reader);
            IEnumerable<string> values = comments
                ? root.DescendantsAndSelf().Where(e => e.Name.LocalName is "comment" or "threadedComment" or "cm" or "author" or "cmAuthor")
                    .SelectMany(e => new[] { e.Value, e.Attributes().FirstOrDefault(a => a.Name.LocalName is "author" or "name")?.Value ?? "" })
                : root.Descendants().Where(e => e.Name.LocalName is "creator" or "lastModifiedBy" or
                    "Application" or "description" or "generator" or "initial-creator").Select(e => e.Value);
            string? tool = values.Select(MatchTool).FirstOrDefault(value => value is not null);
            if (tool is not null)
                return tool;
        }

        return null;
    }

    private static string? MatchTool(string? value) =>
        value is not null && ToolName.Match(value) is { Success: true } match ? match.Value : null;
}