using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SmallFactory;

public sealed class InvalidQuestionsException(string message) : Exception(message);

public sealed class Question
{
    public string? Id { get; set; }
    public string? Decision { get; set; }
    public string? Why { get; set; }
    public string? Blocking { get; set; }
    public string? Follows { get; set; }
    public string? Status { get; set; }
    public string? Recipient { get; set; }
    public string? Answer { get; set; }
    public string? AnsweredBy { get; set; }

    public bool IsBlocking => Blocking == "true";
    public bool IsComplete => Status == "answered" && !string.IsNullOrWhiteSpace(Answer) && !string.IsNullOrWhiteSpace(AnsweredBy);
}

/// <summary>The canonical questions YAML (see docs/cli.md, "Answering questions").</summary>
public sealed class QuestionList
{
    public string? Run { get; set; }
    public string? Step { get; set; }
    public string? Attempt { get; set; }
    public List<Question> Questions { get; set; } = [];

    private static readonly IDeserializer Yaml = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build();

    /// <summary>Reads the YAML without judging it; the operator edits this file by hand.</summary>
    public static QuestionList Parse(string text)
    {
        try { return Yaml.Deserialize<QuestionList?>(text) ?? throw new InvalidQuestionsException("invalid question list: file is empty"); }
        catch (YamlException e) { throw new InvalidQuestionsException($"invalid question list: {e.Message}"); }
    }

    /// <summary>The first blocking question without a complete answer, or null when the Job may continue.</summary>
    public string? FirstIncompleteBlocking() => Questions.FirstOrDefault(q => q.IsBlocking && !q.IsComplete)?.Id;

    /// <summary>What a Job must hand over: a well-formed list with at least one question.</summary>
    public void Validate()
    {
        if (Questions.Count == 0) throw new InvalidQuestionsException("invalid question list: no questions");
        var seen = new HashSet<string>();
        for (var n = 0; n < Questions.Count; n++)
        {
            var q = Questions[n];
            var who = $"question {(string.IsNullOrWhiteSpace(q.Id) ? $"#{n + 1}" : q.Id)}";
            if (q.Id is null || !Regex.IsMatch(q.Id, @"^q\d+$")) throw new InvalidQuestionsException($"invalid question list: {who} has no valid id (q1, q2, …)");
            if (!seen.Add(q.Id)) throw new InvalidQuestionsException($"invalid question list: duplicate id {q.Id}");
            if (string.IsNullOrWhiteSpace(q.Decision) || string.IsNullOrWhiteSpace(q.Why)) throw new InvalidQuestionsException($"invalid question list: {who} needs a decision and why");
            if (q.Blocking is not ("true" or "false")) throw new InvalidQuestionsException($"invalid question list: {who} blocking must be true or false");
            if (q.Status is not ("open" or "partial" or "answered")) throw new InvalidQuestionsException($"invalid question list: {who} status must be open, partial or answered");
            if (q.Status == "answered" && !q.IsComplete) throw new InvalidQuestionsException($"invalid question list: {who} is answered without an answer and answered_by");
            if (q.Follows is not null && !Questions.Any(x => x.Id == q.Follows)) throw new InvalidQuestionsException($"invalid question list: {who} follows unknown question {q.Follows}");
        }
    }

    /// <summary>A later attempt must repeat every earlier question and leave recorded answers as they were.</summary>
    public void CheckCarriedOver(QuestionList earlier)
    {
        foreach (var p in earlier.Questions)
        {
            var n = Questions.FirstOrDefault(q => q.Id == p.Id) ?? throw new InvalidQuestionsException($"invalid question list: earlier question {p.Id} is missing");
            if (!string.IsNullOrWhiteSpace(p.Answer) && (n.Answer != p.Answer || n.AnsweredBy != p.AnsweredBy))
                throw new InvalidQuestionsException($"invalid question list: recorded answer to question {p.Id} was changed");
        }
    }
}
