using SmallFactory.Application;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace SmallFactory.Infrastructure;

/// <summary>One definition file read as raw nodes, so that scalars keep the text the author wrote.</summary>
internal sealed class FactoryYaml(string file)
{
    public InvalidFlowException Invalid(string problem) => new($"invalid definition {file}: {problem}");

    public InvalidFlowException Unsupported(string feature) => Invalid($"'{feature}' is not supported yet");

    /// <summary>The document's root; null when the file is empty.</summary>
    public YamlNode? Root()
    {
        if (!File.Exists(file)) throw Invalid("file not found");
        try
        {
            var stream = new YamlStream();
            using var reader = new StringReader(File.ReadAllText(file));
            stream.Load(reader);
            if (stream.Documents.Count > 1) throw Invalid("more than one YAML document");
            return stream.Documents.Count == 0 || IsNull(stream.Documents[0].RootNode) ? null : stream.Documents[0].RootNode;
        }
        catch (Exception e) when (e is YamlException or ArgumentException or IOException or UnauthorizedAccessException)
        { throw Invalid(e.Message); }
    }

    public static bool IsNull(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain, Value: null or "" or "~" or "null" or "Null" or "NULL" };

    public string Text(YamlNode node, string what) =>
        node is YamlScalarNode s && !IsNull(s) ? s.Value! : throw Invalid($"{what} must be text");

    /// <summary>A mapping's entries in order (a missing value is empty). Keys outside <paramref name="known"/> are refused.</summary>
    public List<(string Key, YamlNode Value)> Map(YamlNode? node, string what, string[]? known = null, params string[] unbuilt)
    {
        if (node is null || IsNull(node)) return [];
        if (node is not YamlMappingNode map) throw Invalid($"{what} must be a mapping");
        return map.Children.Select(pair =>
        {
            var key = Text(pair.Key, $"a key of {what}");
            if (unbuilt.Contains(key)) throw Unsupported(key);
            if (known is not null && !known.Contains(key)) throw Invalid($"unknown key '{key}' in {what}");
            return (key, pair.Value);
        }).ToList();
    }
}
