using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

public sealed class QuestionAnswers : IAnswerCheck
{
    public string? FirstIncompleteBlocking(string text) => QuestionList.Parse(text).FirstIncompleteBlocking();
}
