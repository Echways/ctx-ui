using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace CtxUi.Builder.Runner.Tests;

public sealed class ProjectArchiveTests
{
    private static string Hash(string environment)
    {
        return ProjectArchive.EnvironmentHash(Project.Archive("{\"environment\":" + environment + "}"));
    }

    private static byte[] WithEntry(TarEntry entry)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, true))
        using (var tar = new TarWriter(gzip))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "fastmcp.json")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("""{"environment":{}}"""))
            });
            tar.WriteEntry(entry);
        }

        return compressed.ToArray();
    }

    [Theory]
    [InlineData("fastmcp.json")]
    [InlineData("././fastmcp.json")]
    [InlineData(".//fastmcp.json")]
    public void Equivalent_config_paths_are_refused(string path)
    {
        var archive = Project.Archive(Project.DefaultConfig, (path, "{}"));

        Assert.Throws<ProjectArchiveException>(() => ProjectArchive.EnvironmentHash(archive));
    }

    [Fact]
    public void Empty_files_still_count_towards_the_entry_limit()
    {
        var files = Enumerable.Range(0, ProjectArchive.MaxEntries).Select(i => ($"file-{i}", "")).ToArray();
        var archive = Project.Archive(Project.DefaultConfig, files);

        var failure = Assert.Throws<ProjectArchiveException>(() => ProjectArchive.EnvironmentHash(archive));

        Assert.Contains("entries", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Trailing_compressed_bytes_count_towards_the_tar_limit()
    {
        using var buffer = new MemoryStream();
        buffer.Write(Project.Archive());
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
        {
            var padding = new byte[1024 * 1024];
            for (var index = 0; index < 41; index++)
                gzip.Write(padding);
        }

        var failure = Assert.Throws<ProjectArchiveException>(() => ProjectArchive.EnvironmentHash(buffer.ToArray()));

        Assert.Contains("tar size limit", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Order_of_dependencies_and_keys_does_not_change_the_hash()
    {
        Assert.Equal(
            Hash("""{"python":"3.13","dependencies":["a","b"]}"""),
            Hash("""{"dependencies":["b","a"],"python":"3.13"}"""));
    }

    [Theory]
    [InlineData("""{"python":"3.12","dependencies":["a"]}""")]
    [InlineData("""{"python":"3.13","dependencies":["a==2"]}""")]
    [InlineData("""{"python":"3.13","dependencies":["a","b"]}""")]
    public void Python_or_dependency_change_changes_the_hash(string other)
    {
        Assert.NotEqual(Hash("""{"python":"3.13","dependencies":["a"]}"""), Hash(other));
    }

    [Fact]
    public void Code_changes_do_not_change_the_hash()
    {
        const string config = """{"environment":{"dependencies":["a"]}}""";

        Assert.Equal(
            ProjectArchive.EnvironmentHash(Project.Archive(config, ("mcp/a.py", "1"))),
            ProjectArchive.EnvironmentHash(Project.Archive(config, ("mcp/a.py", "2"))));
    }

    [Theory]
    [InlineData("../evil.py")]
    [InlineData("/etc/passwd")]
    [InlineData("mcp/../../evil.py")]
    public void Paths_outside_the_project_are_refused(string path)
    {
        var archive = WithEntry(new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream([1]) });

        var failure = Assert.Throws<ProjectArchiveException>(() => ProjectArchive.EnvironmentHash(archive));

        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TarEntryType.SymbolicLink)]
    [InlineData(TarEntryType.HardLink)]
    public void Links_are_refused(TarEntryType type)
    {
        var archive = WithEntry(new PaxTarEntry(type, "link") { LinkName = "/etc/passwd" });

        Assert.Throws<ProjectArchiveException>(() => ProjectArchive.EnvironmentHash(archive));
    }

    [Fact]
    public void Archive_that_unpacks_far_beyond_the_project_limit_is_refused()
    {
        var bomb = WithEntry(new PaxTarEntry(TarEntryType.RegularFile, "mcp/bomb.bin")
        {
            DataStream = new MemoryStream(new byte[ProjectArchive.MaxUnpackedBytes + 1])
        });
        Assert.True(bomb.Length < 1024 * 1024);

        var failure = Assert.Throws<ProjectArchiveException>(() => ProjectArchive.EnvironmentHash(bomb));

        Assert.Contains("limit", failure.Message, StringComparison.Ordinal);
    }
}
