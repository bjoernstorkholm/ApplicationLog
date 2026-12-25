using Applications;

namespace ApplicationLog.Tests;

public sealed class RejectionTests
{
    [Fact]
    public void LargeListingsKeepRejectionsWithTheCorrectVisibleFolders()
    {
        using TestDirectory fixture = new();
        HashSet<string> visible = new();
        for (int index = 0; index < 24; index++)
        {
            string name = $"Folder{index:D2}";
            fixture.CreateText(Path.Combine(name, "log.txt"), index % 2 == 0 ? "Rejected" : "Pending");
            if (index < 20)
                visible.Add(name);
        }

        string[] expected = visible.Where(name => int.Parse(name[6..]) % 2 == 0).Order().ToArray();
        Library library = new(fixture.Path);
        ApplicationFiles files = new(fixture.Path);
        Assert.Equal(expected, library.List(".", searchPaths: visible).Where(entry => entry.IsRejected).Select(entry => entry.Name));
        Assert.Equal(expected, files.List("", searchPaths: visible).Where(entry => entry.IsRejected).Select(entry => entry.Name));
    }

    [Theory]
    [InlineData("AFVIST!")]
    [InlineData("Modtaget afslag.")]
    [InlineData("Application rejected")]
    [InlineData("Declined")]
    public void OnlyTheDirectParentOfAMatchingTextFileIsMarked(string marker)
    {
        using TestDirectory fixture = new();
        string file = fixture.CreateText(Path.Combine("Parent", "Child", "response.TXT"), new string(' ', 4094) + marker);
        fixture.CreateText(Path.Combine("Parent", "other.csv"), marker);
        Library library = new(fixture.Path);
        Assert.True(library.HasRejection(Path.Combine("Parent", "Child")));
        Assert.False(library.HasRejection("Parent"));
        File.WriteAllText(file, "Unrejected candidate");
        Assert.False(library.HasRejection(Path.Combine("Parent", "Child")));
    }
}