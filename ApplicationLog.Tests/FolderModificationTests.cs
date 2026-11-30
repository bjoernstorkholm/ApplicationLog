using Applications;

namespace ApplicationLog.Tests;

public sealed class FolderModificationTests
{
    private static readonly DateTime Earlier = new(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Earlier.AddDays(1);

    [Fact]
    public void BothAppsUseNewestFileIncludingLogsInSubfoldersForDateSorting()
    {
        using TestDirectory fixtures = new();
        string directFile = fixtures.CreateText("Alpha/direct.txt", "");
        string nestedFile = fixtures.CreateText("Alpha/Nested/document.pdf", "");
        string log = fixtures.CreateText("Alpha/Nested/LOG.TXT", "");
        string newerFile = fixtures.CreateText("Zebra/letter.docx", "");
        File.SetLastWriteTimeUtc(directFile, Earlier);
        File.SetLastWriteTimeUtc(nestedFile, Later);
        File.SetLastWriteTimeUtc(log, Later.AddDays(10));
        File.SetLastWriteTimeUtc(newerFile, Later.AddDays(1));
        Directory.SetLastWriteTimeUtc(Path.Combine(fixtures.Path, "Alpha"), Later.AddDays(3));

        Library wpf = new(fixtures.Path);
        ApplicationFiles blazor = new(fixtures.Path);

        Assert.Equal(new[] { "Alpha", "Zebra" }, wpf.List(".", TreeSortOrder.DateModified).Select(item => item.Name));
        Assert.Equal(new[] { "Alpha", "Zebra" }, blazor.List("", sortByDate: true).Select(item => item.Name));
        Assert.Equal(Later.AddDays(10), wpf.Describe("Alpha").Modified.ToUniversalTime());
        Assert.Equal(Later.AddDays(10), blazor.Describe("Alpha").Modified.ToUniversalTime());
        Assert.Equal(Later.AddDays(10), wpf.List(".").Single(item => item.Name == "Alpha").Modified.ToUniversalTime());
        Assert.Equal(Later.AddDays(10), blazor.List("").Single(item => item.Name == "Alpha").Modified.ToUniversalTime());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyFoldersUseTheirOwnTimestampAndLogOnlyFoldersUseTheLog(bool withLog)
    {
        using TestDirectory fixtures = new();
        string folder = fixtures.CreateFolder("Empty");
        if (withLog)
        {
            string log = fixtures.CreateText("Empty/log.txt", "");
            File.SetLastWriteTimeUtc(log, Later);
        }

        Directory.SetLastWriteTimeUtc(folder, Earlier);

        Assert.Equal(withLog ? Later : Earlier, new Library(fixtures.Path).Describe("Empty").Modified.ToUniversalTime());
        Assert.Equal(withLog ? Later : Earlier, new ApplicationFiles(fixtures.Path).Describe("Empty").Modified.ToUniversalTime());
    }

    [Fact]
    public void WpfRootAndSubfoldersUseLatestFileIncludingLogs()
    {
        using TestDirectory fixtures = new();
        string document = fixtures.CreateText("Nested/document.pdf", "");
        string log = fixtures.CreateText("Nested/log.txt", "");
        File.SetLastWriteTimeUtc(document, Earlier);
        File.SetLastWriteTimeUtc(log, Later);
        Library library = new(fixtures.Path);

        Assert.Equal(Later, library.Describe(".").Modified.ToUniversalTime());
        Assert.Equal(Later, library.Describe("Nested").Modified.ToUniversalTime());
    }
}