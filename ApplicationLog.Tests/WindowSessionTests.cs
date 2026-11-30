using ApplicationLog.Wpf;

namespace ApplicationLog.Tests;

public sealed class WindowSessionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SearchAndSortChoicesRoundTripWithTreeSelection(int sortIndex)
    {
        using TestDirectory fixtures = new();
        string settings = Path.Combine(fixtures.Path, "session.json");
        string selectedPath = Path.Combine("Nested", "application.pdf");
        WindowSession session = new() { SortIndex = sortIndex, SortDescending = sortIndex == 0, TreePath = selectedPath, SearchText = "application" };

        session.Save(settings);
        WindowSession restored = WindowSession.Load(settings);

        Assert.Equal(sortIndex, restored.SortIndex);
        Assert.Equal(sortIndex == 0, restored.SortDescending);
        Assert.Equal("application", restored.SearchText);
        Assert.Equal(selectedPath, restored.TreePath);
    }

    [Fact]
    public void OldSessionWithoutSortChoiceDefaultsToName()
    {
        using TestDirectory fixtures = new();
        string settings = fixtures.CreateText("session.json", """{"TreePath":"application.pdf"}""");

        WindowSession restored = WindowSession.Load(settings);

        Assert.Equal(0, restored.SortIndex);
        Assert.Equal("application.pdf", restored.TreePath);
    }
}