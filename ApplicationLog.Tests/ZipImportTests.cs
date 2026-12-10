using System.IO.Compression;
using Applications;

namespace ApplicationLog.Tests;

public sealed class ZipImportTests
{
    [Fact]
    public async Task ImportsOnlyNestedFilesAndEmptyFolders()
    {
        using TestDirectory fixture = new();
        string folder = fixture.CreateFolder("Company");
        fixture.CreateText("Company/nested/keep.txt", "keep");
        using MemoryStream archive = Archive("nested/note.txt", "empty/");
        await new Library(fixture.Path).AddCompanyFileAsync("Company", "files.ZIP", archive);
        Assert.False(File.Exists(Path.Combine(folder, "files.ZIP")));
        Assert.Equal("nested/note.txt", File.ReadAllText(Path.Combine(folder, "nested", "note.txt")));
        Assert.True(Directory.Exists(Path.Combine(folder, "empty")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(folder, "nested", "keep.txt")));
    }

    [Fact]
    public async Task ExistingFileWithArchiveNameIsPreserved()
    {
        using TestDirectory fixture = new();
        string existing = fixture.CreateText("Company/files.zip", "existing");
        using MemoryStream archive = Archive("offer.txt");
        await new Library(fixture.Path).AddCompanyFileAsync("Company", "files.zip", archive);
        Assert.Equal("existing", File.ReadAllText(existing));
        Assert.Equal("offer.txt", File.ReadAllText(Path.Combine(fixture.Path, "Company", "offer.txt")));
    }

    [Theory]
    [InlineData("keep.txt")]
    [InlineData("nested/CON.txt")]
    [InlineData("../outside.txt")]
    [InlineData(@"nested\..\outside.txt")]
    public async Task FailedImportPreservesExistingFiles(string rejected)
    {
        using TestDirectory fixture = new();
        string kept = fixture.CreateText(Path.Combine("Company", "keep.txt"), "keep");
        using MemoryStream archive = Archive("nested/first.txt", rejected);
        await Assert.ThrowsAsync<IOException>(() => new Library(fixture.Path).AddFileAsync("Company", "files.zip", archive));
        Assert.Equal(kept, Assert.Single(Directory.GetFiles(fixture.Path, "*", SearchOption.AllDirectories)));
        Assert.False(Directory.Exists(Path.Combine(fixture.Path, "Company", "nested")));
        Assert.Equal("keep", File.ReadAllText(kept));
    }

    private static MemoryStream Archive(params string[] names)
    {
        MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string name in names)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name);
                if (name.EndsWith('/'))
                    continue;

                using StreamWriter writer = new(entry.Open());
                writer.Write(name);
            }
        }

        bytes.Position = 0;

        return bytes;
    }
}