using Applications;

namespace ApplicationLog.Tests;

public sealed class TreeActionTests
{
    [Fact]
    public async Task MenuCommandsOperateOnTheTargetFolderOrTheFilesParent()
    {
        using TestDirectory fixture = new();
        Library library = new(fixture.Path);
        library.CreateFolder(".", "Company");
        library.CreateFolder("Company", "Jobs");
        string jobs = Path.Combine("Company", "Jobs");
        await library.AddFileAsync(library.Describe(jobs).TargetFolder, "note.txt", Stream.Null);
        string note = Path.Combine(jobs, "note.txt");
        Assert.Equal(jobs, library.Describe(note).TargetFolder);
        await library.AddFileAsync(library.Describe(note).TargetFolder, "copy.txt", Stream.Null);
        library.DeleteEntry(note, false);
        Assert.Equal("copy.txt", Assert.Single(library.List(jobs)).Name);
        library.DeleteEntry(jobs, true);
        Assert.Empty(library.List("Company"));
    }

    [Fact]
    public async Task InvalidNamesAndRootDeletionLeaveExistingFilesAlone()
    {
        using TestDirectory fixture = new();
        string kept = fixture.CreateText("Company/keep.txt", "Keep");
        Library library = new(fixture.Path);
        Assert.Throws<ArgumentException>(() => library.DeleteEntry("Company/..", true));
        Assert.Throws<ArgumentException>(() => library.CreateFolder("Company", "../escape"));
        await Assert.ThrowsAsync<IOException>(() => library.AddFileAsync("Company", "keep.txt", Stream.Null));
        Assert.Equal("Keep", File.ReadAllText(kept));
    }
}