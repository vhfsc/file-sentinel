namespace FileSentinel.Infrastructure;

public static class AppPathResolver
{
    public static string ResolveFromAppBase(string configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return Path.GetFullPath(AppContext.BaseDirectory);

        var path = configuredPath.Trim();

        if (!Path.IsPathRooted(path))
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));

        if (OperatingSystem.IsWindows() && IsDriveRootRelative(path))
        {
            var relativePath = path.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relativePath));
        }

        return Path.GetFullPath(path);
    }

    private static bool IsDriveRootRelative(string path)
    {
        var root = Path.GetPathRoot(path);
        return string.Equals(root, Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            || string.Equals(root, Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal);
    }
}