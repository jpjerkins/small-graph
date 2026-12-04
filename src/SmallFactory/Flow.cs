using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace SmallFactory;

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
    public bool? Frozen { get; set; }
}

public static partial class FlowLoader
{
    public const string CheckTests = "CheckTests";
    public const string Commit = "Commit";
    public const string Push = "Push";
    public const string MoveToWorktree = "MoveToWorktree";
    public const string MergeToMain = "MergeToMain";
    public const string CleanUpWorktree = "CleanUpWorktree";
    public const string AwaitApproval = "AwaitApproval";
    public const string CheckRed = "CheckRed";
    public const string CheckTestInventory = "CheckTestInventory";
    public const string CheckCommand = "CheckCommand";

    public static Flow Load(string path)
    {
        var doc = ReadDoc(path);
        if (doc is null) throw new InvalidFlowException($"invalid flow {path}: file is empty");
        if (string.IsNullOrWhiteSpace(doc.Name)) throw new InvalidFlowException("invalid flow: 'name' is required");
        if (doc.Steps is null || doc.Steps.Count == 0) throw new InvalidFlowException("invalid flow: no steps");

        var dir = System.IO.Path.GetDirectoryName(path) ?? ".";
        var ids = new HashSet<string>();
        var steps = ParseMainSteps(doc.Steps, dir, ids);
        var recovery = ParseRecovery(doc.Recovery, dir, ids, steps);
        CheckRoutedIds(steps, recovery);
        var policy = ResolvePolicy(doc.Policy, dir, steps, recovery);
        if (policy != null) CheckPolicy(policy, RoutedMoreThanOnce(steps, recovery));
        return new Flow(doc.Name, path, steps, policy, recovery);
    }

    private static FlowDoc? ReadDoc(string path)
    {
        if (!File.Exists(path)) throw new InvalidFlowException($"flow file not found: {path}");
        try
        {
            return new DeserializerBuilder()
                .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
                .Build().Deserialize<FlowDoc?>(File.ReadAllText(path));
        }
        catch (YamlException e)
        {
            throw new InvalidFlowException($"invalid flow {path}: {(e.InnerException ?? e).Message}");
        }
    }

    private static List<Step> ParseMainSteps(List<StepDoc> docs, string dir, HashSet<string> ids)
    {
        var seen = new HashSet<string>();
        var steps = new List<Step>();
        for (var i = 0; i < docs.Count; i++)
        {
            var at = $"invalid flow: step {i + 1}";
            var st = Parse(docs[i], at, dir, steps);
            if (st.Action is MoveToWorktree or MergeToMain or CleanUpWorktree && !seen.Add(st.Action))
                throw new InvalidFlowException($"{at} ({st.Action}): {st.Action} may appear only once");
            CheckId(st, at, ids);
            steps.Add(st);
        }
        return steps;
    }

    private static Dictionary<string, RecoveryPath> ParseRecovery(
        Dictionary<string, RecoveryDoc?>? docs, string dir, HashSet<string> ids, IReadOnlyList<Step> mainSteps)
    {
        var recovery = new Dictionary<string, RecoveryPath>();
        foreach (var (name, rd) in docs ?? [])
            recovery[name] = ParseRecoveryPath(rd, $"invalid flow: recovery path '{name}'", dir, ids, mainSteps);
        return recovery;
    }

    private static RecoveryPath ParseRecoveryPath(RecoveryDoc? rd, string at, string dir, HashSet<string> ids, IReadOnlyList<Step> mainSteps)
    {
        if (rd?.MaxAttempts is not > 0) throw new InvalidFlowException($"{at}: max_attempts must be a positive integer");
        var rsteps = new List<Step>();
        for (var i = 0; i < (rd.Steps?.Count ?? 0); i++)
        {
            // The loop bound is 0 when Steps is null, so Steps is non-null inside the loop.
            var st = Parse(rd.Steps![i], $"{at}, step {i + 1}", dir, rsteps, allowApproval: false);
            CheckId(st, $"{at}, step {i + 1}", ids);
            rsteps.Add(st);
        }
        if (rd.ReturnTo is { } to && !mainSteps.Any(x => x.Id == to))
            throw new InvalidFlowException($"{at}: return_to '{to}' is not the id of a main step");
        return new RecoveryPath(rd.MaxAttempts.Value, rsteps, rd.ReturnTo);
    }

    private static string? ResolvePolicy(string? policyDoc, string dir, IReadOnlyList<Step> steps, Dictionary<string, RecoveryPath> recovery)
    {
        if (policyDoc != null)
        {
            var policy = System.IO.Path.GetFullPath(policyDoc, dir);
            if (!File.Exists(policy)) throw new InvalidFlowException($"invalid flow: policy file not found: {policy}");
            return policy;
        }
        if (recovery.Count > 0 || steps.Any(x => x.RouteOn is { Count: > 0 }))
            throw new InvalidFlowException("invalid flow: route_on and recovery need a 'policy' file");
        return null;
    }

    /// <summary>Actions that two or more routed Steps (main and recovery together) use: policy rules must tell those apart by id.</summary>
    private static HashSet<string> RoutedMoreThanOnce(IReadOnlyList<Step> steps, Dictionary<string, RecoveryPath> recovery) =>
        steps.Concat(recovery.Values.SelectMany(p => p.Steps)).Where(x => x.RouteOn != null)
            .GroupBy(x => x.Action).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

    private static void CheckRoutedIds(IReadOnlyList<Step> steps, Dictionary<string, RecoveryPath> recovery)
    {
        var shared = RoutedMoreThanOnce(steps, recovery);
        void Check(IReadOnlyList<Step> seq, string at)
        {
            for (var i = 0; i < seq.Count; i++)
                if (seq[i] is { RouteOn: not null, Id: null } x && shared.Contains(x.Action))
                    throw new InvalidFlowException($"{at}step {i + 1} ({x.Action}): id is required because {x.Action} is routed by more than one step");
        }
        Check(steps, "invalid flow: ");
        foreach (var (name, path) in recovery) Check(path.Steps, $"invalid flow: recovery path '{name}', ");
    }

    /// <summary>The policy must parse, and a rule naming a shared routed Action must also match on id (text matches only).</summary>
    private static void CheckPolicy(string policy, HashSet<string> shared)
    {
        RulesEngine.Models.Workflow[] workflows;
        try
        {
            workflows = JsonSerializer.Deserialize<RulesEngine.Models.Workflow[]>(File.ReadAllBytes(policy))
                ?? throw new JsonException("expected a workflow array, found null");
        }
        catch (JsonException e) { throw new InvalidFlowException($"invalid flow: policy {policy}: {e.Message}"); }

        foreach (var rule in AllRules(workflows.SelectMany(w => w?.Rules ?? [])))
        {
            var expr = rule?.Expression ?? "";
            if (Regex.IsMatch(expr, @"(?<![\p{L}\p{Nd}_])id\s*==")) continue;
            if (shared.FirstOrDefault(a => Regex.IsMatch(expr, $@"action\s*==\s*""{Regex.Escape(a)}""")) is { } action)
                throw new InvalidFlowException($"invalid flow: policy rule '{rule?.RuleName}' names action '{action}', which more than one routed step uses; it must also match on id");
        }
    }

    /// <summary>Every rule, including the child rules of composite (And/Or) rules.</summary>
    private static IEnumerable<RulesEngine.Models.Rule?> AllRules(IEnumerable<RulesEngine.Models.Rule?> rules) =>
        rules.SelectMany(r => AllRules(r?.Rules ?? []).Prepend(r));
}
