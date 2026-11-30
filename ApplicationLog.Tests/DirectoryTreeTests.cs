using Applications;

namespace ApplicationLog.Tests;

public sealed class DirectoryTreeTests
{
    [Theory]
    [InlineData(false, false, "alpha.txt", "zebra.txt")]
    [InlineData(false, true, "zebra.txt", "alpha.txt")]
    [InlineData(true, false, "zebra.txt", "alpha.txt")]
    [InlineData(true, true, "alpha.txt", "zebra.txt")]
    public void BothAppsSortInEitherDirectionWithoutMovingLogsOrFolders(bool byDate, bool descending,
        string firstFile, string secondFile)
    {
        using TestDirectory fixtures = new();
        fixtures.CreateFolder("Reports");
        fixtures.CreateText("log.txt", "");
        string alpha = fixtures.CreateText("alpha.txt", "");
        string zebra = fixtures.CreateText("zebra.txt", "");
        DateTime older = new(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(zebra, older);
        File.SetLastWriteTimeUtc(alpha, older.AddDays(1));
        string[] expected = ["log.txt", "Reports", firstFile, secondFile];

        Library desktop = new(fixtures.Path);
        ApplicationFiles web = new(fixtures.Path);
        TreeSortOrder sortOrder = byDate ? TreeSortOrder.DateModified : TreeSortOrder.Name;

        Assert.Equal(expected, desktop.List(".", sortOrder, descending).Select(item => item.Name));
        Assert.Equal(expected, web.List("", byDate, descending).Select(item => item.Name));
    }

    [Fact]
    public void BothAppsSearchNamesIgnoringCaseAndKeepBranchesToNestedMatches()
    {
        using TestDirectory fixtures = new();
        fixtures.CreateText("Applications/2024/Interview Notes.txt", "");
        fixtures.CreateText("Applications/2024/Summary.txt", "");
        fixtures.CreateText("Applications/Interviews/Other.txt", "");
        fixtures.CreateText("Archive/Old.txt", "");
        string[] expected =
        [
            "Applications",
            Path.Combine("Applications", "2024"),
            Path.Combine("Applications", "2024", "Interview Notes.txt"),
            Path.Combine("Applications", "Interviews")
        ];

        Library desktop = new(fixtures.Path);
        ApplicationFiles web = new(fixtures.Path);

        Assert.True(desktop.SearchTree("  INTERVIEW ").SetEquals(expected));
        Assert.True(web.SearchTree("  INTERVIEW ").SetEquals(expected));
        Assert.Empty(desktop.SearchTree("nonexistent"));
        Assert.Empty(web.SearchTree(" "));
        Assert.Empty(web.SearchTree("Applications/2024"));
    }
}