using Applications;

namespace ApplicationLog.Tests;

public sealed class TreeActionTests
{
    [Fact]
    public void ExplorerResolvesTheInvokedFolderOrFilesParent()
    {
        using TestDirectory fixture = new();
        string nested = Path.Combine("Company", "Jobs");
        string folder = fixture.CreateFolder(nested);
        string note = Path.Combine(nested, "note.txt");
        fixture.CreateText(note, "Fixture");
        Library library = new(fixture.Path);
        Assert.Equal(fixture.Path, library.ResolveFolder(library.Describe(".").TargetFolder));
        Assert.Equal(folder, library.ResolveFolder(library.Describe(nested).TargetFolder));
        Assert.Equal(folder, library.ResolveFolder(library.Describe(note).TargetFolder));
        Assert.Throws<DirectoryNotFoundException>(() => library.ResolveFolder(note));
        Assert.Throws<ArgumentException>(() => library.ResolveFolder(".."));
    }

    [Fact]
    public void FilesMoveBetweenParentAndChildWithoutReplacingExistingFiles()
    {
        using TestDirectory fixture = new();
        string original = fixture.CreateText("note.txt", "original");
        string folder = fixture.CreateFolder("Company");
        Library library = new(fixture.Path);
        library.MoveFile("note.txt", "Company");
        Assert.False(File.Exists(original));
        Assert.Equal("original", File.ReadAllText(Path.Combine(folder, "note.txt")));
        File.WriteAllText(original, "keep");
        string child = Path.Combine("Company", "note.txt");
        Assert.Throws<IOException>(() => library.MoveFile(child, "."));
        Assert.Equal("keep", File.ReadAllText(original));
        File.Delete(original);
        library.MoveFile(child, ".");
        Assert.Equal("original", File.ReadAllText(original));
    }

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