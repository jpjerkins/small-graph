namespace SmallFactory.Application;

public sealed class FactoryFrame
{
    public string Sequence { get; set; } = "main";
    public int Step { get; set; }
    public int? Attempt { get; set; }
    /// <summary>Numbers the call that pushed this frame, so that its evidence has its own folders; 0 for the first frame.</summary>
    public int Call { get; set; }
    /// <summary>Automatic retries used by the current Step.</summary>
    public int Retries { get; set; }
    /// <summary>With <see cref="Then"/>: the handler waiting for its call to return.</summary>
    public string? Handling { get; set; }
    public string? Then { get; set; }
    /// <summary>The report that <see cref="Handling"/> came from.</summary>
    public string? Report { get; set; }
    /// <summary>How many times the current attempt has paused.</summary>
    public int Round { get; set; }
    /// <summary>Set only while the attempt is durably paused; cleared before it continues.</summary>
    public PauseRecord? Pause { get; set; }
}

/// <summary>One pause round; the paths are relative to the Run directory.</summary>
public sealed class PauseRecord
{
    public string Result { get; set; } = "";
    /// <summary>The outcome reported; absent from records written before it was kept.</summary>
    public string? Outcome { get; set; }
    public string Handoff { get; set; } = "";
    /// <summary>The original questions, never edited; null for a pause without questions.</summary>
    public string? Questions { get; set; }
    /// <summary>The copy the operator edits.</summary>
    public string? Answers { get; set; }
    /// <summary>The original copy of every artifact the round reported, by name.</summary>
    public Dictionary<string, string> Artifacts { get; set; } = [];
}

/// <summary>The agent a Run's prompt Actions use, fixed at start. A null <see cref="Model"/> is left to the harness.</summary>
public sealed class HarnessSelection
{
    public string Agent { get; set; } = "claude";
    public string Executable { get; set; } = "claude";
    public string? Model { get; set; }
}

/// <summary>The only record of where a Run continues.</summary>
public sealed class FactoryRun
{
    public int Format { get; set; } = 2;
    public string Id { get; set; } = "";
    public string Flow { get; set; } = "";
    public string Workspace { get; set; } = "";
    /// <summary>Where Steps run once a report has moved the Run; null means <see cref="Workspace"/>.</summary>
    public string? CurrentFolder { get; set; }
    public string FactoryVersion { get; set; } = "";
    public string Status { get; set; } = "running";
    /// <summary>Absent from records of command-only Runs written before it was recorded.</summary>
    public HarnessSelection? Harness { get; set; }
    /// <summary>The call stack; the last frame is the active one.</summary>
    public List<FactoryFrame> Frames { get; set; } = [new()];
    public int Calls { get; set; }
    /// <summary>The report files of the attempts that reported, oldest first.</summary>
    public List<string> Reports { get; set; } = [];
}
