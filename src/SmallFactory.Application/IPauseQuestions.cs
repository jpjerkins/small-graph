namespace SmallFactory.Application;

/// <summary>The questions a paused attempt asks the operator.</summary>
public interface IPauseQuestions
{
    /// <returns>Why the list cannot be asked, or null.</returns>
    string? Invalid(string original);
    /// <returns>Why the edited list does not answer the original, or null.</returns>
    string? Refusal(string original, string edited);
}
