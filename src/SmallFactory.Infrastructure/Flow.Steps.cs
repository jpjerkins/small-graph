using SmallFactory.Application;
using SmallFactory.Domain;

namespace SmallFactory.Infrastructure;

public static partial class FlowLoader
{
    private static Step Parse(StepDoc s, string at, string dir, IReadOnlyList<Step> earlier, bool allowApproval = true)
    {
        var step = ParseAction(s, at, dir, earlier);
        if (!allowApproval && step.Action == FlowActions.AwaitApproval) throw new InvalidFlowException($"{at} ({step.Action}): not allowed in a recovery path");
        var route = ParseRouteOn(s, $"{at} ({step.Action})");
        CheckOptions(s, step, at);
        return step with
        {
            Id = s.Id, RouteOn = s.RouteOn is null ? null : route, ReadOnly = s.ReadOnly == true,
            ConfineTo = ParseConfineTo(s, $"{at} ({step.Action})"), OnlyAfterRecovery = s.OnlyAfterRecovery == true,
            Frozen = s.Frozen == true,
        };
    }

    private static List<Outcome> ParseRouteOn(StepDoc s, string where)
    {
        var route = new List<Outcome>();
        foreach (var r in s.RouteOn ?? [])
            route.Add(r switch
            {
                "pass" => Outcome.Pass,
                "fail" => Outcome.Fail,
                _ => throw new InvalidFlowException($"{where}: invalid route_on '{r}' (expected pass or fail)"),
            });
        return route;
    }

    private static List<string>? ParseConfineTo(StepDoc s, string where)
    {
        if (s.ConfineTo is null) return null;
        var entries = s.ConfineTo is List<object> list ? list.Select(e => e as string).ToList() : [s.ConfineTo as string];
        if (entries.Count == 0 || entries.Any(e => string.IsNullOrWhiteSpace(e) || System.IO.Path.IsPathRooted(e) || e.Split('/', '\\').Contains("..")))
            throw new InvalidFlowException($"{where}: confine_to must be a relative path inside the workspace, or a list of them");
        return entries.Select(e => e!.Contains('*') ? e : e.TrimEnd('/') + "/").ToList();
    }

    private static void CheckOptions(StepDoc s, Step step, string at)
    {
        if (s.Id is { } sid && string.IsNullOrWhiteSpace(sid)) throw new InvalidFlowException($"{at} ({step.Action}): id must not be blank");
        if ((s.TestName != null || s.ExpectedFailure != null) && step.Action != FlowActions.CheckRed)
            throw new InvalidFlowException($"{at} ({step.Action}): test_name and expected_failure are only valid for {FlowActions.CheckRed}");
        if (s.BaseCommit != null && step.Action != FlowActions.CheckRed)
            throw new InvalidFlowException($"{at} ({step.Action}): base_commit is only valid for {FlowActions.CheckRed}");
        if (s.Frozen != null && step.Action != FlowActions.CheckTestInventory)
            throw new InvalidFlowException($"{at} ({step.Action}): frozen is only valid for {FlowActions.CheckTestInventory}");
        if ((s.ReadOnly != null || s.ConfineTo != null) && !step.Agentic)
            throw new InvalidFlowException($"{at} ({step.Action}): read_only and confine_to are only valid for agentic Actions");
        if (s.OnlyAfterRecovery != null && step.Action != FlowActions.AwaitApproval)
            throw new InvalidFlowException($"{at} ({step.Action}): only_after_recovery is only valid for {FlowActions.AwaitApproval}");
    }

    private static void CheckId(Step st, string at, HashSet<string> ids)
    {
        if (st.Id != null && !ids.Add(st.Id)) throw new InvalidFlowException($"{at}: duplicate id '{st.Id}'");
    }

    private static Step ParseAction(StepDoc s, string at, string dir, IReadOnlyList<Step> earlier)
    {
        if (string.IsNullOrWhiteSpace(s.Action)) throw new InvalidFlowException($"{at}: 'action' is required");
        var action = s.Action;
        if (s.TimeoutMinutes is <= 0) throw new InvalidFlowException($"{at} ({action}): timeout_minutes must be > 0");

        if (action.StartsWith('/')) return ParseAgentic(s, action, at, dir);
        else if (action == FlowActions.CheckTests) return ParseCheckTests(s, action, at);
        else if (action == FlowActions.CheckRed) return ParseCheckRed(s, action, at);
        else if (action == FlowActions.CheckTestInventory) return ParseCheckTestInventory(s, action, at);
        else if (action == FlowActions.CheckCommand) return ParseCheckCommand(s, action, at);
        else if (action is FlowActions.Commit or FlowActions.Push or FlowActions.MoveToWorktree or FlowActions.MergeToMain or FlowActions.CleanUpWorktree or FlowActions.AwaitApproval)
            return ParseDeterministic(s, action, at, earlier);
        else throw new InvalidFlowException($"{at}: unknown action '{action}' (agentic Actions start with '/'; the deterministic Actions are " +
            $"{FlowActions.CheckTests}, {FlowActions.CheckRed}, {FlowActions.CheckTestInventory}, {FlowActions.CheckCommand}, {FlowActions.Commit}, {FlowActions.Push}, {FlowActions.MoveToWorktree}, {FlowActions.MergeToMain}, {FlowActions.CleanUpWorktree} and {FlowActions.AwaitApproval})");
    }

    private static Step ParseAgentic(StepDoc s, string action, string at, string dir)
    {
        if (s.Command != null || s.CoverageDir != null || s.MinLineRate != null)
            throw new InvalidFlowException($"{at} ({action}): command, coverage_dir and min_line_rate are only valid for {FlowActions.CheckTests}");
        var prompt = System.IO.Path.Combine(dir, "actions", action.TrimStart('/') + ".md");
        if (action.Length < 2 || !File.Exists(prompt))
            throw new InvalidFlowException($"{at} ({action}): prompt file not found: {prompt}");
        return new Step(action, true, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 30), prompt, null, null, 0);
    }

    private static Step ParseCheckTests(StepDoc s, string action, string at)
    {
        if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
        if (string.IsNullOrWhiteSpace(s.CoverageDir)) throw new InvalidFlowException($"{at} ({action}): 'coverage_dir' is required");
        if (System.IO.Path.IsPathRooted(s.CoverageDir) || s.CoverageDir.Split('/', '\\').Contains(".."))
            throw new InvalidFlowException($"{at} ({action}): coverage_dir must be a relative path inside the workspace");
        if (s.MinLineRate is not { } rate) throw new InvalidFlowException($"{at} ({action}): 'min_line_rate' is required");
        if (rate is < 0 or > 1) throw new InvalidFlowException($"{at} ({action}): min_line_rate must be between 0 and 1");
        return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, s.CoverageDir, rate);
    }

    private static Step ParseCheckRed(StepDoc s, string action, string at)
    {
        if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
        if ((s.TestName is not null || s.ExpectedFailure is not null) &&
            (string.IsNullOrWhiteSpace(s.TestName) || string.IsNullOrWhiteSpace(s.ExpectedFailure)))
            throw new InvalidFlowException($"{at} ({action}): test_name and expected_failure must be supplied together or obtained from diagnosis");
        if (s.CoverageDir != null || s.MinLineRate != null)
            throw new InvalidFlowException($"{at} ({action}): coverage_dir and min_line_rate are not valid for {FlowActions.CheckRed}");
        if (s.BaseCommit is { } commit && (commit.Length is not (40 or 64) || !commit.All(char.IsAsciiHexDigit)))
            throw new InvalidFlowException($"{at} ({action}): base_commit must be a full Git commit ID");
        // The check above guarantees ExpectedFailure is set whenever TestName is.
        var expectedRed = s.TestName is null ? null : new RedExpectation(s.TestName, s.ExpectedFailure!);
        return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, null, 0,
            ExpectedRed: expectedRed, RedBaseCommit: s.BaseCommit);
    }

    private static Step ParseCheckTestInventory(StepDoc s, string action, string at)
    {
        if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
        if (s.CoverageDir != null || s.MinLineRate != null)
            throw new InvalidFlowException($"{at} ({action}): coverage_dir and min_line_rate are not valid for {FlowActions.CheckTestInventory}");
        return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, null, 0);
    }

    private static Step ParseCheckCommand(StepDoc s, string action, string at)
    {
        if (string.IsNullOrWhiteSpace(s.Command)) throw new InvalidFlowException($"{at} ({action}): 'command' is required");
        if (s.CoverageDir != null || s.MinLineRate != null)
            throw new InvalidFlowException($"{at} ({action}): coverage_dir and min_line_rate are not valid for {FlowActions.CheckCommand}");
        return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 15), null, s.Command, null, 0);
    }

    private static Step ParseDeterministic(StepDoc s, string action, string at, IReadOnlyList<Step> earlier)
    {
        if (s.Command != null || s.CoverageDir != null || s.MinLineRate != null)
            throw new InvalidFlowException($"{at} ({action}): command, coverage_dir and min_line_rate are only valid for {FlowActions.CheckTests}");
        var needs = action == FlowActions.MergeToMain ? FlowActions.MoveToWorktree : action == FlowActions.CleanUpWorktree ? FlowActions.MergeToMain : null;
        if (needs != null && !earlier.Any(x => x.Action == needs))
            throw new InvalidFlowException($"{at} ({action}): requires an earlier {needs} step");
        return new Step(action, false, TimeSpan.FromMinutes(s.TimeoutMinutes ?? 5), null, null, null, 0);
    }
}
