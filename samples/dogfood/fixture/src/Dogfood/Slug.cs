namespace Dogfood;

public static class Slug
{
    public static string From(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.ToLowerInvariant().Replace(' ', '-');
    }
}
