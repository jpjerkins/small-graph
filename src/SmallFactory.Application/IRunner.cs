using SmallFactory.Domain;

namespace SmallFactory.Application;

public sealed record JobContext(
    Step Step, string JobId, string JobDir, string RunDir, string Workspace,
    string IntentCopy, string ChangesPath, IJournal Journal, IGit Git, IRunStore Store, string? TriggerEvidence = null, RedExpectation? RedCheck = null,
    int Attempt = 1, string? PreviousQuestions = null, string? PreviousHandoff = null,
    string? StartFolder = null); // where the Run began; null when it is the Workspace

public interface IRunner
{
    Task<JobResult> RunAsync(JobContext job, CancellationToken ct);
}
