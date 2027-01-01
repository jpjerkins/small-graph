namespace SmallFactory.Infrastructure;

public static class Evidence
{
    public static string Tail(string s, int max = 500) { s = s.Trim(); return s.Length <= max ? s : "…" + s[^max..]; }
}
