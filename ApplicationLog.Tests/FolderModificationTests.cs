using Applications;

namespace ApplicationLog.Tests;

public sealed class FolderModificationTests
{
    private static readonly DateTime Earlier = new(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Earlier.AddDays(1);

    [Fact]
    public void BothAppsUseNewestNonLogFileInSubfoldersForDateSorting()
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

        Assert.Equal(new[] { "Zebra", "Alpha" }, wpf.List(".", TreeSortOrder.DateModified).Select(item => item.Name));
        Assert.Equal(new[] { "Zebra", "Alpha" }, blazor.List("", sortByDate: true).Select(item => item.Name));
        Assert.Equal(Later, wpf.Describe("Alpha").Modified.ToUniversalTime());
        Assert.Equal(Later, blazor.Describe("Alpha").Modified.ToUniversalTime());
        Assert.Equal(Later, wpf.List(".").Single(item => item.Name == "Alpha").Modified.ToUniversalTime());
        Assert.Equal(Later, blazor.List("").Single(item => item.Name == "Alpha").Modified.ToUniversalTime());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyOrLogOnlyFoldersUseTheirOwnTimestamp(bool withLog)
    {
        using TestDirectory fixtures = new();
        string folder = fixtures.CreateFolder("Empty");
        if (withLog)
        {
            string log = fixtures.CreateText("Empty/log.txt", "");
            File.SetLastWriteTimeUtc(log, Later);
        }

        Directory.SetLastWriteTimeUtc(folder, Earlier);

        Assert.Equal(Earlier, new Library(fixtures.Path).Describe("Empty").Modified.ToUniversalTime());
        Assert.Equal(Earlier, new ApplicationFiles(fixtures.Path).Describe("Empty").Modified.ToUniversalTime());
    }
}