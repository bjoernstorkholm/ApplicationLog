using Applications;

namespace ApplicationLog.Tests;

public sealed class RejectionTests
{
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