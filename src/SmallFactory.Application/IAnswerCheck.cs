namespace SmallFactory.Application;

public sealed class InvalidQuestionsException(string message) : Exception(message);

/// <summary>Judges a Run's answered question list.</summary>
public interface IAnswerCheck
{
    /// <summary>The first blocking question without a complete answer, or null when the Job may continue.</summary>
    /// <exception cref="InvalidQuestionsException">The list is invalid.</exception>
    string? FirstIncompleteBlocking(string text);
}
