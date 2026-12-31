using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>Actions that leave their name in trace.txt, for Flows with calls and handlers.</summary>
internal static class SequenceEnv
{
    private const string Done = "done: { exit-code: 0, result: success, state: complete }";

    /// <summary>Exit 0 passed, 1 repairable, 2 crashed (execution failure), 3 unsure.</summary>
    private const string Judged = """
        passed: { exit-code: 0, result: success, state: complete }
        repairable: { exit-code: 1, result: fail, state: complete }
        crashed: { exit-code: 2, result: fail, state: failed }
        unsure: { exit-code: 3, result: undetermined, state: complete }
        """;

    /// <summary>Actions whose only outcome is success, so inherited handlers for other names never reach them.</summary>
    public static void Plain(this FactoryEnv env, params string[] names)
    {
        foreach (var name in names) env.Command(name, $"echo {name} >> trace.txt", Done);
    }

    /// <summary>An Action that exits with the given codes in turn; the last one repeats.</summary>
    public static void Judge(this FactoryEnv env, string name, params int[] codes) =>
        env.Command(name, $"echo {name} >> trace.txt\nn=$(grep -cx {name} trace.txt)\nset -- {string.Join(' ', codes)}\n" +
            "[ $n -gt $# ] && n=$#\neval exit \\${$n}", Judged);

    public static void MainFlow(this FactoryEnv env, string yaml) => env.Write("flows/small.yaml", yaml);

    public static void Recovery(this FactoryEnv env, string yaml) => env.Write("flows/recovery.yaml", yaml);

    public static string Trace(this FactoryEnv env) =>
        File.Exists(env.InWorkspace("trace.txt")) ? string.Join(' ', File.ReadAllLines(env.InWorkspace("trace.txt"))) : "";

    /// <summary>Whether a Run record holds this text as a value anywhere; the Intent doesn't fix where.</summary>
    public static bool Holds(string runYaml, string value)
    {
        static bool Find(object? node, string value) => node switch
        {
            string s => s.Equals(value, StringComparison.OrdinalIgnoreCase),
            IDictionary<object, object> map => map.Values.Any(v => Find(v, value)),
            IEnumerable<object> list => list.Any(v => Find(v, value)),
            _ => false,
        };
        return Find(new DeserializerBuilder().Build().Deserialize<object>(File.ReadAllText(runYaml)), value);
    }
}
