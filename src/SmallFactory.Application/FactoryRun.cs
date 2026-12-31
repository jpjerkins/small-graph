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
