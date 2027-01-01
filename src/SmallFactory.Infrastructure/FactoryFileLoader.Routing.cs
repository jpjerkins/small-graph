using System.Globalization;
using SmallFactory.Domain;
using YamlDotNet.RepresentationModel;

namespace SmallFactory.Infrastructure;

public sealed partial class FactoryFileLoader
{
    private sealed record DefinitionFile(FactoryYaml Yaml, Dictionary<string, YamlNode> Sequences, Dictionary<string, Handler> On);

    /// <summary>Loads the Sequences reachable from the first one visited, resolving calls and handlers.</summary>
    private sealed class Routing(string root, string flow)
    {
        private readonly Dictionary<string, DefinitionFile> _files = [];
        private readonly Dictionary<string, (ActionDefinition Action, Dictionary<string, string?> Parameters)> _actions = [];
        private readonly List<string> _calling = [];

        public Dictionary<string, IReadOnlyList<FactoryNode>> Sequences { get; } = [];
        public List<string> Files { get; } = ["factory.yaml", flow];

        /// <summary>Loads a Sequence and everything it can call; returns its key.</summary>
        public string Visit(string file, string name)
        {
            var key = file == flow ? name : $"{file}#{name}";
            var source = File(file);
            if (_calling.Contains(key)) throw source.Yaml.Invalid($"recursive call of sequence '{name}' in {file}");
            if (Sequences.ContainsKey(key)) return key;
            if (!source.Sequences.TryGetValue(name, out var node) || node is not YamlSequenceNode { Children.Count: > 0 } list)
                throw source.Yaml.Invalid($"sequence '{name}' is missing or empty");
            _calling.Add(key);
            Sequences[key] = list.Children.Select(child => Node(file, source, child)).ToList();
            _calling.Remove(key);
            return key;
        }

        private DefinitionFile File(string file)
        {
            if (_files.TryGetValue(file, out var loaded)) return loaded;
            var yaml = new FactoryYaml(Path.Combine(root, file));
            var keys = yaml.Map(yaml.Root(), "the file", file == "factory.yaml" ? ["on"] : ["sequences", "on"])
                .ToDictionary(k => k.Key, k => k.Value);
            Files.Add(file);
            return _files[file] = new DefinitionFile(yaml,
                yaml.Map(keys.GetValueOrDefault("sequences"), "sequences").ToDictionary(s => s.Key, s => s.Value),
                Handlers(yaml, keys.GetValueOrDefault("on")));
        }

        /// <summary>Handlers with their call targets still as written.</summary>
        private static Dictionary<string, Handler> Handlers(FactoryYaml yaml, YamlNode? node) =>
            yaml.Map(node, "on").ToDictionary(h => h.Key, h =>
            {
                var keys = yaml.Map(h.Value, $"handler {h.Key}", ["call", "then"], "goto").ToDictionary(k => k.Key, k => k.Value);
                if (!keys.TryGetValue("then", out var then)) throw yaml.Invalid($"handler {h.Key} needs a then");
                return new Handler(keys.TryGetValue("call", out var call) ? yaml.Text(call, "call") : null, yaml.Text(then, "then") switch
                {
                    "next" => Disposition.Next, "fail" => Disposition.Fail, "retry" => Disposition.Retry,
                    "resume" => Disposition.Resume,
                    var other => throw yaml.Invalid($"invalid then '{other}'"),
                });
            });

        /// <summary>A call target as written in <paramref name="file"/>.</summary>
        private string Call(string file, string target)
        {
            var hash = target.LastIndexOf('#');
            if (hash < 0) return Visit(file, target);
            var written = target[..hash];
            if (written.Length == 0 || Path.IsPathRooted(written) || LeavesRoot(written))
                throw File(file).Yaml.Invalid($"call target {target} is outside the factory root or names no file");
            return Visit(Path.GetRelativePath(root, Path.GetFullPath(written, root)), target[(hash + 1)..]);
        }

        private FactoryNode Node(string file, DefinitionFile source, YamlNode node)
        {
            var yaml = source.Yaml;
            string name;
            List<(string Key, YamlNode Value)> settings = [];
            if (node is YamlScalarNode) name = yaml.Text(node, "a Step");
            else
            {
                if (yaml.Map(node, "a Step") is not [var (key, value)]) throw yaml.Invalid("a Step is one Action name");
                if (key == "call") return new FactoryCall(Call(file, yaml.Text(value, "call")));
                if (key == "goto") throw yaml.Unsupported(key);
                name = key;
                settings = yaml.Map(value, $"Step {name}", ["with", "on", "retries"]);
            }
            var set = settings.ToDictionary(s => s.Key, s => s.Value);

            if (!_actions.TryGetValue(name, out var loaded)) _actions[name] = loaded = Action(root, name, Files);
            var given = yaml.Map(set.GetValueOrDefault("with"), $"'with' of {name}")
                .Where(p => !FactoryYaml.IsNull(p.Value))
                .ToDictionary(p => p.Key, p => p.Value);
            var from = given.Where(p => p.Value is YamlMappingNode).ToDictionary(p => p.Key,
                p => yaml.Map(p.Value, $"parameter {p.Key} of {name}", ["from"]) is [var (_, field)]
                    ? yaml.Text(field, "from") : throw yaml.Invalid($"parameter {p.Key} of {name} needs a from"));
            if (given.Keys.FirstOrDefault(k => !loaded.Parameters.ContainsKey(k)) is { } unknown)
                throw yaml.Invalid($"unknown parameter '{unknown}' for {name}");
            var with = loaded.Parameters.ToDictionary(p => p.Key,
                p => from.ContainsKey(p.Key) ? p.Value ?? ""
                    : given.TryGetValue(p.Key, out var v) ? yaml.Text(v, $"parameter {p.Key} of {name}")
                    : p.Value ?? throw yaml.Invalid($"{name} requires parameter '{p.Key}'"));

            var retries = 1;
            if (set.TryGetValue("retries", out var r)
                && !int.TryParse(yaml.Text(r, "retries"), NumberStyles.None, CultureInfo.InvariantCulture, out retries))
                throw yaml.Invalid($"retries of {name} must be a whole number");

            return new FactoryStep(loaded.Action, with, Effective(file, source, loaded.Action, set.GetValueOrDefault("on")), retries, from);
        }

        /// <summary>For each declared outcome, the handler of the nearest scope: Step, file, factory.</summary>
        private Dictionary<string, Handler> Effective(string file, DefinitionFile source, ActionDefinition action, YamlNode? on)
        {
            var step = Handlers(source.Yaml, on);
            if (step.Keys.FirstOrDefault(k => action.Outcomes.All(o => o.Name != k)) is { } undeclared)
                throw source.Yaml.Invalid($"{action.Name} declares no outcome '{undeclared}'");

            var effective = new Dictionary<string, Handler>();
            foreach (var outcome in action.Outcomes)
            {
                var from = file;
                if (!step.TryGetValue(outcome.Name, out var handler) && !source.On.TryGetValue(outcome.Name, out handler))
                {
                    from = "factory.yaml";
                    if (!File(from).On.TryGetValue(outcome.Name, out handler)) continue;
                }
                if (outcome.State != AttemptState.Paused && handler.Then == Disposition.Resume)
                    throw File(from).Yaml.Invalid($"'{outcome.Name}' of {action.Name} is not a paused outcome: 'then: resume' is not allowed");
                if (outcome.State == AttemptState.Failed && handler.Then != Disposition.Fail)
                    throw File(from).Yaml.Invalid($"'{outcome.Name}' of {action.Name} is a failed outcome: only 'then: fail' is allowed");
                if (outcome.State == AttemptState.Paused && handler.Then == Disposition.Next)
                    throw File(from).Yaml.Invalid($"'{outcome.Name}' of {action.Name} is a paused outcome: only resume, retry or fail are allowed");
                effective[outcome.Name] = handler.Call is { } target ? handler with { Call = Call(from, target) } : handler;
            }
            return effective;
        }
    }
}
