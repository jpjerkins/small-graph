using System.Security.Cryptography;
using SmallFactory.Application;
using SmallFactory.Domain;

namespace SmallFactory.Infrastructure;

public sealed class RulesEngineRouter : IRecoveryRouter
{
    /// <summary>Asks the RulesEngine policy which recovery path (a rule's SuccessEvent) applies; exactly one rule must match.</summary>
    public async Task<RecoveryDecision> EvaluateAsync(string policyFile, Step step, Outcome outcome, string? reason)
    {
        var bytes = File.ReadAllBytes(policyFile);
        var revision = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var workflows = System.Text.Json.JsonSerializer.Deserialize<RulesEngine.Models.Workflow[]>(bytes)
            ?? throw new InvalidOperationException($"policy {policyFile} is empty");
        var results = await new RulesEngine.RulesEngine(workflows).ExecuteAllRulesAsync("recovery",
            new RulesEngine.Models.RuleParameter("action", step.Action), new RulesEngine.Models.RuleParameter("id", step.Id ?? ""),
            new RulesEngine.Models.RuleParameter("outcome", outcome.ToString().ToLowerInvariant()), new RulesEngine.Models.RuleParameter("reason", reason ?? ""));
        var hits = results.Where(x => x.IsSuccess).ToList();
        return hits.Count switch
        {
            0 => new RecoveryDecision(null, null, "policy selected no recovery path", revision),
            1 => new RecoveryDecision(hits[0].Rule.RuleName, hits[0].Rule.SuccessEvent, null, revision),
            _ => new RecoveryDecision(null, null, $"policy selected conflicting recovery paths ({string.Join(", ", hits.Select(h => h.Rule.RuleName))})", revision),
        };
    }
}
