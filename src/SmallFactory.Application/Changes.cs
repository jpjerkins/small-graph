using System.Text;

namespace SmallFactory.Application;

public sealed record Changes(IReadOnlyList<string> Added, IReadOnlyList<string> Modified, IReadOnlyList<string> Deleted)
{
    public string ToMarkdown()
    {
        var sb = new StringBuilder("# Workspace changes since Run start\n");
        void Section(string title, IReadOnlyList<string> l)
        {
            sb.Append($"\n## {title} ({l.Count})\n\n");
            if (l.Count == 0) sb.Append("(none)\n");
            foreach (var f in l) sb.Append($"- {f}\n");
        }
        Section("Added", Added); Section("Modified", Modified); Section("Deleted", Deleted);
        return sb.ToString();
    }
}
