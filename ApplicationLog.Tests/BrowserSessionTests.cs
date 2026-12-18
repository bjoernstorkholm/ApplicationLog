using System.Text.Json;

namespace ApplicationLog.Tests;

public sealed class BrowserSessionTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    [Fact]
    public void BrowserStateKeepsSearchSortAndTheSelectedPreviewTogether()
    {
        BrowserSession session = new()
        {
            SearchText = "interview",
            FreeText = "agenda",
            SortByDate = true,
            SortDescending = false,
            SelectedTreePath = "Notes",
            PreviewPath = "application.pdf",
            ExpandedFolders = ["Notes"]
        };

        BrowserSession restored = JsonSerializer.Deserialize<BrowserSession>(JsonSerializer.Serialize(session, Options), Options)!;

        Assert.Equal("interview", restored.SearchText);
        Assert.Equal("agenda", restored.FreeText);
        Assert.True(restored.SortByDate);
        Assert.False(restored.SortDescending);
        Assert.Equal("Notes", restored.SelectedTreePath);
        Assert.Equal("application.pdf", restored.PreviewPath);
        Assert.Equal(new[] { "Notes" }, restored.ExpandedFolders);
    }

    [Fact]
    public void OlderBrowserStateKeepsItsSortWithoutActivatingAFilter()
    {
        BrowserSession restored = JsonSerializer.Deserialize<BrowserSession>("""{"sortByDate":true}""", Options)!;

        Assert.True(restored.SortByDate);
        Assert.Null(restored.SortDescending);
        Assert.Empty(restored.FreeText);
        Assert.True(string.IsNullOrEmpty(restored.SearchText));
    }
}