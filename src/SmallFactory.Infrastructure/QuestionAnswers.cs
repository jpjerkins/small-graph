using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

public sealed class QuestionAnswers : IAnswerCheck, IPauseQuestions
{
    public string? Invalid(string original)
    {
        try { QuestionList.Parse(original).Validate(); return null; }
        catch (InvalidQuestionsException e) { return e.Message; }
    }

    public string? Refusal(string original, string edited)
    {
        try
        {
            var asked = QuestionList.Parse(original);
            var answered = QuestionList.Parse(edited);
            answered.Validate();
            static object Fixed(Question q) => (q.Id, q.Decision, q.Why, q.Blocking, q.Follows);
            var same = (asked.Run, asked.Step, asked.Attempt) == (answered.Run, answered.Step, answered.Attempt)
                && asked.Questions.Select(Fixed).ToHashSet().SetEquals(answered.Questions.Select(Fixed))
                && asked.Questions.Count == answered.Questions.Count;
            if (!same) return "only status, recipient, answer and answered_by may be edited, and no question added or removed";
            return answered.FirstIncompleteBlocking() is { } id ? $"blocking question {id} has no complete answer" : null;
        }
        catch (InvalidQuestionsException e) { return e.Message; }
    }

    public string? FirstIncompleteBlocking(string text) => QuestionList.Parse(text).FirstIncompleteBlocking();
}
