using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FileSentinel.Infrastructure;

public static class AppSettingsFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetPath() => AppPathResolver.ResolveFromAppBase("./appsettings.json");

    public static T? ReadSection<T>(string sectionName) where T : class
    {
        var root = ReadRoot();
        var section = root[sectionName];
        return section is null ? null : JsonSerializer.Deserialize<T>(section.ToJsonString(), JsonOptions);
    }

    public static void WriteSections(params (string SectionName, object Value)[] sections)
    {
        var root = ReadRoot();

        foreach (var (sectionName, value) in sections)
            root[sectionName] = JsonSerializer.SerializeToNode(value, JsonOptions);

        WriteRoot(root);
    }

    private static JsonObject ReadRoot()
    {
        var path = GetPath();
        if (!File.Exists(path))
            return [];

        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void WriteRoot(JsonObject root)
    {
        var path = GetPath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(path, root.ToJsonString(JsonOptions));
    }
}