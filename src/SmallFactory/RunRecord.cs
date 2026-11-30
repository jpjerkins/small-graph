using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SmallFactory;

public sealed class IntentRef { public string Path { get; set; } = ""; public string Sha256 { get; set; } = ""; }

public sealed class JobRecord
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "";
    public string Runner { get; set; } = "";
    public string Status { get; set; } = "running";
    public string? Outcome { get; set; }
    public string? Summary { get; set; }
    public string? Reason { get; set; }
    public string Started { get; set; } = "";
    public string? Ended { get; set; }
    public string Evidence { get; set; } = "";
}

/// <summary>The YAML Run record; rewritten atomically at every state change.</summary>
public sealed class RunRecord
{
    private static readonly ISerializer Yaml = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();

    public string Id { get; set; } = "";
    public string Flow { get; set; } = "";
    public IntentRef Intent { get; set; } = new();
    public string Workspace { get; set; } = "";
    public string? Worktree { get; set; }
    public string Status { get; set; } = "running";
    public string? Outcome { get; set; }
    public string Started { get; set; } = "";
    public string? Ended { get; set; }
    public string? Reason { get; set; }
    public List<JobRecord> Jobs { get; set; } = [];

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Yaml.Serialize(this));
        File.Move(tmp, path, overwrite: true);
    }
}
