using Applications;

namespace ApplicationLog.Tests;

public sealed class CompanyUploadTests
{
    [Fact]
    public async Task AddsFileToCompanyAndKeepsOriginalOnDuplicate()
    {
        using TestDirectory fixture = new();
        string company = fixture.CreateFolder("Company");
        Library library = new(fixture.Path);
        using MemoryStream first = new([0, 1, 255]);
        using MemoryStream duplicate = new([5]);
        await library.AddCompanyFileAsync("Company", "notes.bin", first);
        await Assert.ThrowsAsync<IOException>(() => library.AddCompanyFileAsync("Company", "notes.bin", duplicate));

        string uploaded = Assert.Single(Directory.GetFiles(company));
        Assert.Equal("notes.bin", Path.GetFileName(uploaded));
        Assert.Equal(new byte[] { 0, 1, 255 }, File.ReadAllBytes(uploaded));
    }

    [Theory]
    [InlineData(".", "notes.txt")]
    [InlineData("Company/Team", "notes.txt")]
    [InlineData("Company", "../notes.txt")]
    [InlineData("Company", @"..\notes.txt")]
    [InlineData("Company", "notes.txt:stream")]
    public async Task RejectsInvalidDestinations(string company, string name)
    {
        using TestDirectory fixture = new();
        fixture.CreateFolder("Company/Team");
        Library library = new(fixture.Path);
        await Assert.ThrowsAsync<ArgumentException>(() => library.AddCompanyFileAsync(company, name, Stream.Null));
        Assert.Empty(Directory.GetFiles(fixture.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task FailedCopyLeavesNoPartialFile()
    {
        using TestDirectory fixture = new();
        string company = fixture.CreateFolder("Company");
        Library library = new(fixture.Path);
        MemoryStream closed = new();
        closed.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => library.AddCompanyFileAsync("Company", "partial.txt", closed));
        Assert.Empty(Directory.GetFiles(company));
    }
}