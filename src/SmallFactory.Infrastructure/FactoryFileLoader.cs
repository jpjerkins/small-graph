using System.Globalization;
using System.Text.RegularExpressions;
using SmallFactory.Application;
using SmallFactory.Domain;
using YamlDotNet.RepresentationModel;

namespace SmallFactory.Infrastructure;

/// <summary>Loads a Flow and everything it uses from the factory root: the nearest folder with a factory.yaml.</summary>
public sealed partial class FactoryFileLoader : IFactoryLoader
{
    /// <summary>Whether the file is for this engine: it has a top-level <c>sequences</c> key.</summary>
    public static bool IsFactoryFlow(string path)
    {
        try { return new FactoryYaml(path).Root() is YamlMappingNode map && map.Children.ContainsKey(new YamlScalarNode("sequences")); }
        catch (InvalidFlowException) { return false; } // the old loader reports it
    }

    public FactoryFlow Load(string flowPath)
    {
        var root = Path.GetDirectoryName(flowPath);
        while (root is not null && !File.Exists(Path.Combine(root, "factory.yaml"))) root = Path.GetDirectoryName(root);
        if (root is null) throw new InvalidFlowException($"invalid definition {flowPath}: no factory.yaml at or above it");

        var factory = new FactoryYaml(Path.Combine(root, "factory.yaml"));
        factory.Map(factory.Root(), "the factory file", [], "on");

        var files = new List<string> { "factory.yaml", Path.GetRelativePath(root, flowPath) };
        var actions = new Dictionary<string, (ActionDefinition Action, Dictionary<string, string?> Parameters)>();
        var yaml = new FactoryYaml(flowPath);
        List<(string Key, YamlNode Value)> sequences = [];
        foreach (var (_, value) in yaml.Map(yaml.Root(), "the Flow", ["sequences"], "on"))
            sequences = yaml.Map(value, "sequences");
        if (sequences.Where(s => s.Key != "main").Select(s => s.Key).FirstOrDefault() is { } other)
            throw yaml.Unsupported($"sequence {other}");
        if (sequences is not [(_, YamlSequenceNode { Children.Count: > 0 } main)]) throw yaml.Invalid("'main' is missing or empty");

        var steps = main.Children.Select(node => Step(yaml, root, node, actions, files)).ToList();
        return new FactoryFlow(root, files[1], steps, files.Distinct().ToList());
    }

    private static FactoryStep Step(FactoryYaml yaml, string root, YamlNode node,
        Dictionary<string, (ActionDefinition Action, Dictionary<string, string?> Parameters)> actions, List<string> files)
    {
        string name;
        List<(string Key, YamlNode Value)> settings = [];
        if (node is YamlScalarNode) name = yaml.Text(node, "a Step");
        else
        {
            if (yaml.Map(node, "a Step") is not [var (key, value)]) throw yaml.Invalid("a Step is one Action name");
            if (key is "call" or "goto") throw yaml.Unsupported(key);
            name = key;
            settings = yaml.Map(value, $"Step {name}", ["with"], "on", "retries");
        }

        if (!actions.TryGetValue(name, out var loaded)) actions[name] = loaded = Action(root, name, files);
        var given = settings.SelectMany(s => yaml.Map(s.Value, $"'with' of {name}"))
            .Where(p => !FactoryYaml.IsNull(p.Value))
            .ToDictionary(p => p.Key, p => yaml.Text(p.Value, $"parameter {p.Key} of {name}"));
        if (given.Keys.FirstOrDefault(k => !loaded.Parameters.ContainsKey(k)) is { } unknown)
            throw yaml.Invalid($"unknown parameter '{unknown}' for {name}");
        var with = loaded.Parameters.ToDictionary(p => p.Key,
            p => given.GetValueOrDefault(p.Key) ?? p.Value ?? throw yaml.Invalid($"{name} requires parameter '{p.Key}'"));
        return new FactoryStep(loaded.Action, with);
    }

    private static (ActionDefinition, Dictionary<string, string?>) Action(string root, string name, List<string> files)
    {
        // A plain name keeps both the Action file and its evidence folder where they belong.
        if (name.Contains('/') || name.Contains('\\')) throw new InvalidFlowException($"invalid Action name '{name}': it is not a file name");
        var relative = Path.Combine("actions", name + ".yaml");
        var yaml = new FactoryYaml(Path.Combine(root, relative));
        var keys = yaml.Map(yaml.Root(), "the Action", ["script", "command", "prompt", "outcomes", "timeout", "parameters"],
            "needs", "may-change", "changes-folder").ToDictionary(k => k.Key, k => k.Value);
        files.Add(relative);

        if (new[] { "script", "command", "prompt" }.Count(keys.ContainsKey) != 1)
            throw yaml.Invalid("an Action has exactly one of script, command or prompt");

        // A file the Action uses: inside the factory root, and pinned with the Run.
        string Source(YamlNode node, string what)
        {
            var written = yaml.Text(node, what);
            var full = Path.GetFullPath(written, root);
            if (Path.IsPathRooted(written) || LeavesRoot(written))
                throw yaml.Invalid($"{what} {written} is outside the factory root");
            if (!File.Exists(full)) throw yaml.Invalid($"{what} {written} not found");
            files.Add(Path.GetRelativePath(root, full));
            return full;
        }

        string? script = null, command = null, prompt = null;
        if (keys.TryGetValue("command", out var c)) command = yaml.Text(c, "command");
        else if (keys.TryGetValue("script", out var s)) script = Source(s, "script");
        else
        {
            try { prompt = File.ReadAllText(Source(keys["prompt"], "prompt")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw yaml.Invalid(e.Message); }
        }

        var parameters = new Dictionary<string, string?>();
        foreach (var (key, value) in yaml.Map(keys.GetValueOrDefault("parameters"), "parameters"))
        {
            if (!ParameterName().IsMatch(key) || parameters.Keys.Any(k => EnvName(k) == EnvName(key)))
                throw yaml.Invalid($"invalid or duplicate parameter name '{key}'");
            parameters[key] = FactoryYaml.IsNull(value) ? null : yaml.Text(value, $"default of {key}");
        }

        var timeout = keys.TryGetValue("timeout", out var t) ? Timeout(yaml, t) : TimeSpan.FromMinutes(30);
        var outcomes = Outcomes(yaml, keys.GetValueOrDefault("outcomes"));
        if (prompt is not null && outcomes.Any(o => o.ExitCode is not null)) throw yaml.Invalid("a prompt outcome cannot have an exit-code");
        return (new ActionDefinition(name, script, command, timeout, outcomes, prompt), parameters);
    }

    // Even a path that comes back in would miss the pinned copy, which has another folder name.
    private static bool LeavesRoot(string relative)
    {
        var depth = 0;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            if (part == "..") { if (--depth < 0) return true; }
            else if (part is not ("" or ".")) depth++;
        return false;
    }

    internal static string EnvName(string parameter) => "SMALL_GRAPH_WITH_" + parameter.ToUpperInvariant().Replace('-', '_');

    private static TimeSpan Timeout(FactoryYaml yaml, YamlNode node)
    {
        var text = yaml.Text(node, "timeout");
        var m = Duration().Match(text);
        var unit = m.Groups[2].Value switch { "h" => 3600, "m" => 60, _ => 1 };
        // The upper bound is the longest a timer can wait.
        if (!m.Success || !long.TryParse(m.Groups[1].Value, out var n) || n > 4_294_967 / unit)
            throw yaml.Invalid($"invalid timeout '{text}': use a whole number followed by s, m or h");
        return TimeSpan.FromSeconds(n * unit);
    }

    private static List<ActionOutcome> Outcomes(FactoryYaml yaml, YamlNode? node)
    {
        var outcomes = yaml.Map(node, "outcomes").Select(o =>
        {
            var keys = yaml.Map(o.Value, $"outcome {o.Key}", ["result", "state", "description", "exit-code"], "artifacts")
                .ToDictionary(k => k.Key, k => k.Value);
            string Required(string key) => keys.TryGetValue(key, out var v) ? yaml.Text(v, key) : throw yaml.Invalid($"outcome {o.Key} needs a {key}");
            var result = Required("result") switch
            {
                "success" => ActionResult.Success, "fail" => ActionResult.Fail, "undetermined" => ActionResult.Undetermined,
                var other => throw yaml.Invalid($"invalid result '{other}'"),
            };
            var state = Required("state") switch
            {
                "complete" => AttemptState.Complete, "failed" => AttemptState.Failed, "paused" => throw yaml.Unsupported("state: paused"),
                var other => throw yaml.Invalid($"invalid state '{other}'"),
            };
            if (state == AttemptState.Failed && result == ActionResult.Success) throw yaml.Invalid("state: failed cannot have result: success");
            int? exit = null;
            if (keys.TryGetValue("exit-code", out var e))
                exit = byte.TryParse(yaml.Text(e, "exit-code"), NumberStyles.None, CultureInfo.InvariantCulture, out var code)
                    ? code : throw yaml.Invalid("exit-code must be a number from 0 to 255");
            var description = keys.TryGetValue("description", out var d) && !FactoryYaml.IsNull(d) ? yaml.Text(d, "description") : null;
            return new ActionOutcome(o.Key, result, state, exit, description);
        }).ToList();

        if (outcomes.Count == 0) throw yaml.Invalid("an Action needs at least one outcome");
        var codes = outcomes.Where(o => o.ExitCode is not null).Select(o => o.ExitCode).ToList();
        if (codes.Count > 0 && (codes.Count != outcomes.Count || codes.Distinct().Count() != codes.Count))
            throw yaml.Invalid("either every outcome has its own exit-code or none does");
        return outcomes;
    }

    [GeneratedRegex(@"^([0-9]+)([smh])\z")]
    private static partial Regex Duration();

    [GeneratedRegex(@"^[A-Za-z0-9_-]+\z")]
    private static partial Regex ParameterName();
}
