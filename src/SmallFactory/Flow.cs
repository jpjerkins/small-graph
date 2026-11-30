using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace SmallFactory;

public sealed record Step(
    string Action, bool Agentic, TimeSpan Timeout,
    string? PromptFile, string? Command, string? CoverageDir, double MinLineRate)
{
    /// <summary>Action name without the leading slash, used for Job ids.</summary>
    public string Slug => Action.TrimStart('/').ToLowerInvariant();
}

public sealed record Flow(string Name, string Path, IReadOnlyList<Step> Steps);

public sealed class InvalidFlowException(string message) : Exception(message);

/// <summary>YAML shape; unknown keys make YamlDotNet throw, which we surface as an InvalidFlowException.</summary>
public sealed class FlowDoc
{
    public string? Name { get; set; }
    public List<StepDoc>? Steps { get; set; }
}

public sealed class StepDoc
{
    public string? Action { get; set; }
    public double? TimeoutMinutes { get; set; }
    public string? Command { get; set; }
    public string? CoverageDir { get; set; }
    public double? MinLineRate { get; set; }
}

public static class FlowLoader
{
    public const string CheckTests = "CheckTests";
    public const string Commit = "Commit";
    public const string Push = "Push";
    public const string MoveToWorktree = "MoveToWorktree";
    public const string MergeToMain = "MergeToMain";
    public const string CleanUpWorktree = "CleanUpWorktree";
    public const string AwaitApproval = "AwaitApproval";

    public static Flow Load(string path)
    {
        if (!File.Exists(path)) throw new InvalidFlowException($"flow file not found: {path}");
        FlowDoc? doc;
        try
        {
            doc = new DeserializerBuilder()
                .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
                .Build().Deserialize<FlowDoc?>(File.ReadAllText(path));
        }
        catch (YamlException e)
        {
            throw new InvalidFlowException($"invalid flow {path}: {(e.InnerException ?? e).Message}");
        }

        if (doc is null) throw new InvalidFlowException($"invalid flow {path}: file is empty");
        if (string.IsNullOrWhiteSpace(doc.Name)) throw new InvalidFlowException("invalid flow: 'name' is required");
        if (doc.Steps is null || doc.Steps.Count == 0) throw new InvalidFlowException("invalid flow: no steps");

        var dir = System.IO.Path.GetDirectoryName(path) ?? ".";
        var seen = new HashSet<string>();
        var steps = new List<Step>();
        for (var i = 0; i < doc.Steps.Count; i++)
        {
            var s = doc.Steps[i];
            var at = $"invalid flow: step {i + 1}";
            if (string.IsNullOrWhiteSpace(s.Action)) throw new InvalidFlowException($"{at}: 'action' is required");
            var action = s.Action;
            if (!seen.Add(action)) throw new InvalidFlowException($"{at}: duplicate action '{action}'");
            if (s.TimeoutMinutes is <= 0) throw new InvalidFlowException($"{at} ({action}): timeout_minutes must be > 0");

            if (action.StartsWith('/'))
            {
                if (s.Command != null || s.CoverageDir != null || s.MinLineRate != null)
                    throw new InvalidFlowException($"{at} ({action}): command, coverage_dir and min_line_rate are only valid for {CheckTests}");
                var prompt = System.IO.Path.Combine(dir, "actions", action.TrimStart('/') + ".md");
                if (action.Length < 2 || !File.Exists(prompt))
                    throw new InvalidFlowException($"{at} ({action}): prompt file not found: {prompt}");
                steps.Add(new Step(action, true, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 30), prompt, null, null, 0));
            }
            else if (action == CheckTests)
            {
                if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
                if (string.IsNullOrWhiteSpace(s.CoverageDir)) throw new InvalidFlowException($"{at} ({action}): 'coverage_dir' is required");
                if (System.IO.Path.IsPathRooted(s.CoverageDir) || s.CoverageDir.Split('/', '\\').Contains(".."))
                    throw new InvalidFlowException($"{at} ({action}): coverage_dir must be a relative path inside the workspace");
                if (s.MinLineRate is not { } rate) throw new InvalidFlowException($"{at} ({action}): 'min_line_rate' is required");
                if (rate is < 0 or > 1) throw new InvalidFlowException($"{at} ({action}): min_line_rate must be between 0 and 1");
                steps.Add(new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, s.CoverageDir, rate));
            }
            else if (action is Commit or Push or MoveToWorktree or MergeToMain or CleanUpWorktree or AwaitApproval)
            {
                if (s.Command != null || s.CoverageDir != null || s.MinLineRate != null)
                    throw new InvalidFlowException($"{at} ({action}): command, coverage_dir and min_line_rate are only valid for {CheckTests}");
                var needs = action == MergeToMain ? MoveToWorktree : action == CleanUpWorktree ? MergeToMain : null;
                if (needs != null && !steps.Any(x => x.Action == needs))
                    throw new InvalidFlowException($"{at} ({action}): requires an earlier {needs} step");
                steps.Add(new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 5), null, null, null, 0));
            }
            else throw new InvalidFlowException($"{at}: unknown action '{action}' (agentic Actions start with '/'; the deterministic Actions are {CheckTests}, {Commit}, {Push}, {MoveToWorktree}, {MergeToMain}, {CleanUpWorktree} and {AwaitApproval})");
        }
        return new Flow(doc.Name, path, steps);
    }
}
