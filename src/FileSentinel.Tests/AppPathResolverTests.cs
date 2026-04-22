using FluentAssertions;
using FileSentinel.Infrastructure;

namespace FileSentinel.Tests;

public class AppPathResolverTests
{
    [Fact]
    public void ResolveFromAppBase_RelativePath_ResolvesFromAppBase()
    {
        var result = AppPathResolver.ResolveFromAppBase("./data/test.db");

        result.Should().Contain("data");
        result.Should().Contain("test.db");
        Path.IsPathRooted(result).Should().BeTrue();
    }

    [Fact]
    public void ResolveFromAppBase_DotSlashPrefix_ResolvesFromAppBase()
    {
        var result = AppPathResolver.ResolveFromAppBase("./skills");

        result.Should().EndWith("skills");
        Path.IsPathRooted(result).Should().BeTrue();
        result.Should().StartWith(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[..3],
            because: "should resolve relative to app base directory");
    }

    [Fact]
    public void ResolveFromAppBase_SlashPrefix_ResolvesFromAppBase_OnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;

        var result = AppPathResolver.ResolveFromAppBase("/data/test.db");

        result.Should().Contain("data");
        result.Should().Contain("test.db");
        Path.IsPathRooted(result).Should().BeTrue();
    }

    [Fact]
    public void ResolveFromAppBase_EmptyString_ReturnsAppBase()
    {
        var result = AppPathResolver.ResolveFromAppBase("");

        result.Should().NotBeNullOrWhiteSpace();
        Path.IsPathRooted(result).Should().BeTrue();
    }

    [Fact]
    public void ResolveFromAppBase_AbsolutePath_ReturnsAsIs()
    {
        string absolutePath;
        if (OperatingSystem.IsWindows())
            absolutePath = @"C:\some\absolute\path.db";
        else
            absolutePath = "/some/absolute/path.db";

        var result = AppPathResolver.ResolveFromAppBase(absolutePath);

        result.Should().Be(Path.GetFullPath(absolutePath));
    }

    [Fact]
    public void ResolveFromAppBase_SkillsDirectory_ConsistentAcrossFormats()
    {
        var dotSlash = AppPathResolver.ResolveFromAppBase("./skills");
        var plain = AppPathResolver.ResolveFromAppBase("skills");

        dotSlash.Should().Be(plain,
            because: "'./skills' and 'skills' should resolve to the same absolute path");
    }

    [Fact]
    public void ResolveFromAppBase_DataPath_ConsistentAcrossFormats()
    {
        var dotSlash = AppPathResolver.ResolveFromAppBase("./data/filesentinel.db");
        var plain = AppPathResolver.ResolveFromAppBase("data/filesentinel.db");

        dotSlash.Should().Be(plain);
    }
}
