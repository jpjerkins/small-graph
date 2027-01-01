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

        var flow = Path.GetRelativePath(root, flowPath);
        var routing = new Routing(root, flow);
        routing.Visit(flow, "main");
        return new FactoryFlow(root, flow, routing.Sequences, routing.Files.Distinct().ToList());
    }

    private static (ActionDefinition, Dictionary<string, string?>) Action(string root, string name, List<string> files)
    {
        // A plain name keeps both the Action file and its evidence folder where they belong.
        if (name.Contains('/') || name.Contains('\\')) throw new InvalidFlowException($"invalid Action name '{name}': it is not a file name");
        var relative = Path.Combine("actions", name + ".yaml");
        var yaml = new FactoryYaml(Path.Combine(root, relative));
        var keys = yaml.Map(yaml.Root(), "the Action", ["script", "command", "prompt", "outcomes", "timeout", "parameters", "may-change", "changes-folder"],
            "needs").ToDictionary(k => k.Key, k => k.Value);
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
        List<string>? mayChange = null;
        if (keys.TryGetValue("may-change", out var m))
        {
            mayChange = Names(yaml, m, "may-change");
            if (mayChange.FirstOrDefault(p => Path.IsPathRooted(p) || p.Split('/').Any(s => s is "." or "..")) is { } outside)
                throw yaml.Invalid($"may-change {outside} is not a plain workspace-relative path");
        }
        var changesFolder = keys.TryGetValue("changes-folder", out var f) && yaml.Text(f, "changes-folder") switch
        {
            "true" => true, "false" => false, var other => throw yaml.Invalid($"invalid changes-folder '{other}'"),
        };
        return (new ActionDefinition(name, script, command, timeout, outcomes, prompt, mayChange, changesFolder), parameters);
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
            var keys = yaml.Map(o.Value, $"outcome {o.Key}", ["result", "state", "description", "exit-code", "artifacts", "outputs", "guidance"])
                .ToDictionary(k => k.Key, k => k.Value);
            string Required(string key) => keys.TryGetValue(key, out var v) ? yaml.Text(v, key) : throw yaml.Invalid($"outcome {o.Key} needs a {key}");
            var result = Required("result") switch
            {
                "success" => ActionResult.Success, "fail" => ActionResult.Fail, "undetermined" => ActionResult.Undetermined,
                var other => throw yaml.Invalid($"invalid result '{other}'"),
            };
            var state = Required("state") switch
            {
                "complete" => AttemptState.Complete, "failed" => AttemptState.Failed, "paused" => AttemptState.Paused,
                var other => throw yaml.Invalid($"invalid state '{other}'"),
            };
            if (state == AttemptState.Failed && result == ActionResult.Success) throw yaml.Invalid("state: failed cannot have result: success");
            if (state == AttemptState.Paused && result == ActionResult.Success) throw yaml.Invalid("state: paused cannot have result: success");
            var artifacts = keys.TryGetValue("artifacts", out var a) ? Names(yaml, a, "artifacts") : null;
            if (artifacts?.FirstOrDefault(n => !ParameterName().IsMatch(n)) is { } bad) throw yaml.Invalid($"invalid artifact name '{bad}'");
            var outputs = keys.TryGetValue("outputs", out var u) ? Names(yaml, u, "outputs") : null;
            if (outputs?.FirstOrDefault(n => !ParameterName().IsMatch(n) || n is "outcome" or "summary" or "artifacts" or "result" or "state")
                is { } reserved) throw yaml.Invalid($"invalid output name '{reserved}'");
            int? exit = null;
            if (keys.TryGetValue("exit-code", out var e))
                exit = byte.TryParse(yaml.Text(e, "exit-code"), NumberStyles.None, CultureInfo.InvariantCulture, out var code)
                    ? code : throw yaml.Invalid("exit-code must be a number from 0 to 255");
            var description = keys.TryGetValue("description", out var d) && !FactoryYaml.IsNull(d) ? yaml.Text(d, "description") : null;
            var guidance = keys.TryGetValue("guidance", out var g) && !FactoryYaml.IsNull(g) ? yaml.Text(g, "guidance") : null;
            return new ActionOutcome(o.Key, result, state, exit, description, artifacts, outputs, guidance);
        }).ToList();

        if (outcomes.Count == 0) throw yaml.Invalid("an Action needs at least one outcome");
        var codes = outcomes.Where(o => o.ExitCode is not null).Select(o => o.ExitCode).ToList();
        if (codes.Count > 0 && (codes.Count != outcomes.Count || codes.Distinct().Count() != codes.Count))
            throw yaml.Invalid("either every outcome has its own exit-code or none does");
        return outcomes;
    }

    private static List<string> Names(FactoryYaml yaml, YamlNode node, string what) =>
        node is YamlSequenceNode list ? list.Children.Select(c => yaml.Text(c, what)).ToList() : throw yaml.Invalid($"{what} must be a list");

    [GeneratedRegex(@"^([0-9]+)([smh])\z")]
    private static partial Regex Duration();

    [GeneratedRegex(@"^[A-Za-z0-9_-]+\z")]
    private static partial Regex ParameterName();
}
