using System.Text.Json;
using OneOf;

namespace SmallFactory.Application;

/// <summary>Asks a coding agent one question and returns its structured answer.</summary>
public interface IAgent
{
    string Name { get; }

    /// <summary>The capacity source this agent draws from.</summary>
    AgentCapacity Capacity { get; }

    Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct);
}

public sealed record AgentRequest(string Prompt, string JsonSchema, AgentMode Mode, TimeSpan Timeout);

/// <summary>The agent works in <see cref="Dir"/> and may read, edit and run commands.</summary>
public sealed record EditWorkspace(string Dir);

/// <summary>The agent can only answer from the prompt.</summary>
public sealed record NoTools;

[GenerateOneOf]
public partial class AgentMode : OneOfBase<EditWorkspace, NoTools>;

/// <summary><see cref="Stdout"/> and <see cref="Stderr"/> are the agent's own output; <see cref="Metadata"/> is what it reports about the session.</summary>
public sealed record AgentReply(string Stdout, string Stderr, IReadOnlyList<KeyValuePair<string, JsonElement>> Metadata, AgentResult Result);

public sealed record AgentAnswered(JsonElement Output);

public sealed record AgentNotStarted(string Executable, string Error);

public sealed record AgentCancelled;

public sealed record AgentTimedOut;

public sealed record AgentExited(int ExitCode);

public sealed record AgentInvalidJson(string Message);

public sealed record AgentReportedError(string Subtype, string Result);

public sealed record AgentNoStructuredOutput(string Subtype);

[GenerateOneOf]
public partial class AgentResult : OneOfBase<AgentAnswered, AgentNotStarted, AgentCancelled, AgentTimedOut, AgentExited, AgentInvalidJson, AgentReportedError, AgentNoStructuredOutput>;
