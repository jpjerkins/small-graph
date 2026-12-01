using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace SmallFactory;

public sealed record Step(
    string Action, bool Agentic, TimeSpan Timeout,
    string? PromptFile, string? Command, string? CoverageDir, double MinLineRate,
    string? Id = null, IReadOnlyList<Outcome>? RouteOn = null,
    bool ReadOnly = false, string? ConfineTo = null, bool OnlyAfterRecovery = false, RedExpectation? ExpectedRed = null,
    string? RedBaseCommit = null)
{
    /// <summary>Action name without the leading slash, used for Job ids.</summary>
    public string Slug => Action.TrimStart('/').ToLowerInvariant();
}

public sealed record RecoveryPath(int MaxAttempts, IReadOnlyList<Step> Steps, string? ReturnTo);

public sealed record Flow(string Name, string Path, IReadOnlyList<Step> Steps,
    string? Policy = null, IReadOnlyDictionary<string, RecoveryPath>? Recovery = null);

public sealed class InvalidFlowException(string message) : Exception(message);

/// <summary>YAML shape; unknown keys make YamlDotNet throw, which we surface as an InvalidFlowException.</summary>
public sealed class FlowDoc
{
    public string? Name { get; set; }
    public List<StepDoc>? Steps { get; set; }
    public string? Policy { get; set; }
    public Dictionary<string, RecoveryDoc?>? Recovery { get; set; }
}

public sealed class RecoveryDoc
{
    public int? MaxAttempts { get; set; }
    public List<StepDoc>? Steps { get; set; }
    public string? ReturnTo { get; set; }
}

public sealed class StepDoc
{
    public string? Action { get; set; }
    public double? TimeoutMinutes { get; set; }
    public string? Command { get; set; }
    public string? CoverageDir { get; set; }
    public double? MinLineRate { get; set; }
    public string? Id { get; set; }
    public List<string>? RouteOn { get; set; }
    public bool? ReadOnly { get; set; }
    public string? ConfineTo { get; set; }
    public bool? OnlyAfterRecovery { get; set; }
    public string? TestName { get; set; }
    public string? ExpectedFailure { get; set; }
    public string? BaseCommit { get; set; }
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
    public const string CheckRed = "CheckRed";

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

        Step ParseStep(StepDoc s, string at, IReadOnlyList<Step> earlier)
        {
            if (string.IsNullOrWhiteSpace(s.Action)) throw new InvalidFlowException($"{at}: 'action' is required");
            var action = s.Action;
            if (s.TimeoutMinutes is <= 0) throw new InvalidFlowException($"{at} ({action}): timeout_minutes must be > 0");

            if (action.StartsWith('/'))
            {
                if (s.Command != null || s.CoverageDir != null || s.MinLineRate != null)
                    throw new InvalidFlowException($"{at} ({action}): command, coverage_dir and min_line_rate are only valid for {CheckTests}");
                var prompt = System.IO.Path.Combine(dir, "actions", action.TrimStart('/') + ".md");
                if (action.Length < 2 || !File.Exists(prompt))
                    throw new InvalidFlowException($"{at} ({action}): prompt file not found: {prompt}");
                return new Step(action, true, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 30), prompt, null, null, 0);
            }
            else if (action == CheckTests)
            {
                if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
                if (string.IsNullOrWhiteSpace(s.CoverageDir)) throw new InvalidFlowException($"{at} ({action}): 'coverage_dir' is required");
                if (System.IO.Path.IsPathRooted(s.CoverageDir) || s.CoverageDir.Split('/', '\\').Contains(".."))
                    throw new InvalidFlowException($"{at} ({action}): coverage_dir must be a relative path inside the workspace");
                if (s.MinLineRate is not { } rate) throw new InvalidFlowException($"{at} ({action}): 'min_line_rate' is required");
                if (rate is < 0 or > 1) throw new InvalidFlowException($"{at} ({action}): min_line_rate must be between 0 and 1");
                return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, s.CoverageDir, rate);
            }
            else if (action == CheckRed)
            {
                if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
                if ((s.TestName is not null || s.ExpectedFailure is not null) &&
                    (string.IsNullOrWhiteSpace(s.TestName) || string.IsNullOrWhiteSpace(s.ExpectedFailure)))
                    throw new InvalidFlowException($"{at} ({action}): test_name and expected_failure must be supplied together or obtained from diagnosis");
                if (s.CoverageDir != null || s.MinLineRate != null) throw new InvalidFlowException($"{at} ({action}): coverage_dir and min_line_rate are not valid for {CheckRed}");
                if (s.BaseCommit is { } commit && (commit.Length is not (40 or 64) || !commit.All(char.IsAsciiHexDigit)))
                    throw new InvalidFlowException($"{at} ({action}): base_commit must be a full Git commit ID");
                var expectedRed = s.TestName is null ? null : new RedExpectation(s.TestName, s.ExpectedFailure!);
                return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, null, 0,
                    ExpectedRed: expectedRed, RedBaseCommit: s.BaseCommit);
            }
            else if (action is Commit or Push or MoveToWorktree or MergeToMain or CleanUpWorktree or AwaitApproval)
            {
                if (s.Command != null || s.CoverageDir != null || s.MinLineRate != null)
                    throw new InvalidFlowException($"{at} ({action}): command, coverage_dir and min_line_rate are only valid for {CheckTests}");
                var needs = action == MergeToMain ? MoveToWorktree : action == CleanUpWorktree ? MergeToMain : null;
                if (needs != null && !earlier.Any(x => x.Action == needs))
                    throw new InvalidFlowException($"{at} ({action}): requires an earlier {needs} step");
                return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 5), null, null, null, 0);
            }
            else throw new InvalidFlowException($"{at}: unknown action '{action}' (agentic Actions start with '/'; the deterministic Actions are {CheckTests}, {CheckRed}, {Commit}, {Push}, {MoveToWorktree}, {MergeToMain}, {CleanUpWorktree} and {AwaitApproval})");
        }

        Step Parse(StepDoc s, string at, IReadOnlyList<Step> earlier, bool allowApproval = true)
        {
            var step = ParseStep(s, at, earlier);
            if (!allowApproval && step.Action == AwaitApproval) throw new InvalidFlowException($"{at} ({step.Action}): not allowed in a recovery path");
            var route = new List<Outcome>();
            foreach (var r in s.RouteOn ?? [])
                route.Add(r switch { "pass" => Outcome.Pass, "fail" => Outcome.Fail, _ => throw new InvalidFlowException($"{at} ({step.Action}): invalid route_on '{r}' (expected pass or fail)") });
            if (s.Id is { } sid && string.IsNullOrWhiteSpace(sid)) throw new InvalidFlowException($"{at} ({step.Action}): id must not be blank");
            if ((s.TestName != null || s.ExpectedFailure != null) && step.Action != CheckRed)
                throw new InvalidFlowException($"{at} ({step.Action}): test_name and expected_failure are only valid for {CheckRed}");
            if (s.BaseCommit != null && step.Action != CheckRed)
                throw new InvalidFlowException($"{at} ({step.Action}): base_commit is only valid for {CheckRed}");
            if ((s.ReadOnly != null || s.ConfineTo != null) && !step.Agentic) throw new InvalidFlowException($"{at} ({step.Action}): read_only and confine_to are only valid for agentic Actions");
            if (s.OnlyAfterRecovery != null && step.Action != AwaitApproval) throw new InvalidFlowException($"{at} ({step.Action}): only_after_recovery is only valid for {AwaitApproval}");
            if (s.ConfineTo is { } cp && (string.IsNullOrWhiteSpace(cp) || System.IO.Path.IsPathRooted(cp) || cp.Split('/', '\\').Contains("..")))
                throw new InvalidFlowException($"{at} ({step.Action}): confine_to must be a relative path inside the workspace");
            return step with
            {
                Id = s.Id, RouteOn = s.RouteOn is null ? null : route, ReadOnly = s.ReadOnly == true,
                ConfineTo = s.ConfineTo is null ? null : s.ConfineTo.TrimEnd('/') + "/", OnlyAfterRecovery = s.OnlyAfterRecovery == true,
            };
        }

        var seen = new HashSet<string>();
        var ids = new HashSet<string>();
        void CheckId(Step st, string at)
        {
            if (st.Id != null && !ids.Add(st.Id)) throw new InvalidFlowException($"{at}: duplicate id '{st.Id}'");
        }

        var steps = new List<Step>();
        for (var i = 0; i < doc.Steps.Count; i++)
        {
            var at = $"invalid flow: step {i + 1}";
            var st = Parse(doc.Steps[i], at, steps);
            if (!seen.Add(st.Action)) throw new InvalidFlowException($"{at}: duplicate action '{st.Action}'");
            CheckId(st, at);
            steps.Add(st);
        }

        var recovery = new Dictionary<string, RecoveryPath>();
        foreach (var (name, rd) in doc.Recovery ?? [])
        {
            var at = $"invalid flow: recovery path '{name}'";
            if (rd?.MaxAttempts is not > 0) throw new InvalidFlowException($"{at}: max_attempts must be a positive integer");
            var rsteps = new List<Step>();
            for (var i = 0; i < (rd.Steps?.Count ?? 0); i++)
            {
                var st = Parse(rd.Steps![i], $"{at}, step {i + 1}", rsteps, allowApproval: false);
                CheckId(st, $"{at}, step {i + 1}");
                rsteps.Add(st);
            }
            if (rd.ReturnTo is { } to && !steps.Any(x => x.Id == to))
                throw new InvalidFlowException($"{at}: return_to '{to}' is not the id of a main step");
            recovery[name] = new RecoveryPath(rd.MaxAttempts.Value, rsteps, rd.ReturnTo);
        }

        string? policy = null;
        if (doc.Policy != null)
        {
            policy = System.IO.Path.GetFullPath(doc.Policy, dir);
            if (!File.Exists(policy)) throw new InvalidFlowException($"invalid flow: policy file not found: {policy}");
        }
        else if (recovery.Count > 0 || steps.Any(x => x.RouteOn is { Count: > 0 }))
            throw new InvalidFlowException("invalid flow: route_on and recovery need a 'policy' file");
        return new Flow(doc.Name, path, steps, policy, recovery);
    }
}
