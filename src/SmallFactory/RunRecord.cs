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
    public int? Attempt { get; set; }
    public string? Questions { get; set; }
    public string? Handoff { get; set; }
}

public sealed class StepRecord
{
    public string Action { get; set; } = "";
    public bool Agentic { get; set; }
    public double TimeoutMinutes { get; set; }
    public string? PromptFile { get; set; }
    public string? Command { get; set; }
    public string? CoverageDir { get; set; }
    public double MinLineRate { get; set; }
    public RedExpectation? ExpectedRed { get; set; }
    public string? RedBaseCommit { get; set; }
    public bool Frozen { get; set; }

    public static StepRecord From(Step s) => new()
    {
        Action = s.Action, Agentic = s.Agentic, TimeoutMinutes = s.Timeout.TotalMinutes,
        PromptFile = s.PromptFile, Command = s.Command, CoverageDir = s.CoverageDir, MinLineRate = s.MinLineRate, ExpectedRed = s.ExpectedRed,
        RedBaseCommit = s.RedBaseCommit, Frozen = s.Frozen,
    };

    public Step ToStep() => new(Action, Agentic, TimeSpan.FromMinutes(TimeoutMinutes), PromptFile, Command, CoverageDir, MinLineRate,
        ExpectedRed: ExpectedRed, RedBaseCommit: RedBaseCommit, Frozen: Frozen);
}

/// <summary>What a paused Run needs to resume: the recorded Flow, where to continue, and the reviewed candidate.</summary>
public sealed class ApprovalRecord
{
    public int NextStep { get; set; }
    public string Current { get; set; } = "";
    public string Candidate { get; set; } = "";
    public string TargetBranch { get; set; } = "";
    public string TargetCommit { get; set; } = "";
    public List<StepRecord> Steps { get; set; } = [];
}

/// <summary>What a Run waiting for answers needs to resume: the Step to re-enter, where the work is, and a digest of the handed-off candidate.</summary>
public sealed class AwaitingRecord
{
    public int StepIndex { get; set; }
    public string Current { get; set; } = "";
    public string Digest { get; set; } = "";
    // Everything below is absent from records written before recovery Jobs could wait.
    /// <summary>The workspace hashes that changes are measured against; a fresh process cannot retake them.</summary>
    public Dictionary<string, string>? Baseline { get; set; }
    /// <summary>The files a confined Job may touch, fixed before its first attempt (their original copies stay in its Job directory).</summary>
    public List<string>? Allowed { get; set; }
    /// <summary>The recovery path StepIndex points into; null for the main sequence.</summary>
    public string? Path { get; set; }
    public Dictionary<string, int> Attempts { get; set; } = [];
    public List<string> TriggerJobs { get; set; } = [];
    public List<string> RecoveryJobs { get; set; } = [];
    public string? TriggerEvidence { get; set; }
    public string? RedTestName { get; set; }
    public string? RedExpectedFailure { get; set; }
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
    public ApprovalRecord? Approval { get; set; }
    public AwaitingRecord? Awaiting { get; set; }
    public List<JobRecord> Jobs { get; set; } = [];

    public static RunRecord Load(string path) =>
        new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build().Deserialize<RunRecord>(File.ReadAllText(path));

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Yaml.Serialize(this));
        File.Move(tmp, path, overwrite: true);
    }
}
