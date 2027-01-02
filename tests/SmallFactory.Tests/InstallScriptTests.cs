using System.Diagnostics;
using System.Text.RegularExpressions;

namespace SmallFactory.Tests;

/// <summary>`scripts/install.sh` installs a self-contained factory root, and the skills and README point at it.</summary>
public class InstallScriptTests : IDisposable
{
    private static readonly string[] DefinitionDirs = ["flows", "actions", "skills", "scripts", "docs"];
    private static readonly string[] Skills = ["intent", "factory-run"];

    private readonly ScriptEnv _env = new();
    private readonly string _dotnet;

    public InstallScriptTests() =>
        // a fake `dotnet publish <project> ... -o <dir>`; the CLI it leaves prints its SMALL_GRAPH_HOME
        _dotnet = _env.Script("dotnet", """
            project=$2
            while [ $# -gt 0 ]; do [ "$1" = -o ] && out=$2; shift; done
            case $project in *Providers/Git/*) name=small-graph-git ;; *Providers/DotNet/*) name=small-graph-dotnet ;; *) name=small-graph ;; esac
            mkdir -p "$out"
            printf '#!/bin/sh\nprintf %%s "$SMALL_GRAPH_HOME"\n' > "$out/$name"
            chmod +x "$out/$name"
            """);

    public void Dispose() => _env.Dispose();

    private string At(string relative) => Path.Combine(_env.Root, relative);
    private string Home => At("home");
    private string Bin => At("bin");

    private static (int Code, string Output) Sh(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output + error.Result);
    }

    /// <summary>Runs the shipped install.sh with a fake HOME; PREFIX and SMALL_GRAPH_HOME are unset when null.</summary>
    private void Install(string? prefix, string? home = null)
    {
        Directory.CreateDirectory(Home);
        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = _env.Root };
        psi.ArgumentList.Add(Path.Combine(TestEnv.RepoRoot, "scripts", "install.sh"));
        psi.Environment["PATH"] = Path.GetDirectoryName(_dotnet) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        psi.Environment["HOME"] = Home;
        psi.Environment["BIN_DIR"] = Bin;
        psi.Environment.Remove("PREFIX");
        psi.Environment.Remove("SMALL_GRAPH_HOME");
        if (prefix != null) psi.Environment["PREFIX"] = prefix;
        if (home != null) psi.Environment["SMALL_GRAPH_HOME"] = home;

        var (code, output) = Sh(psi);

        Assert.True(code == 0, output);
    }

    private string WrapperHome(string? preset = null)
    {
        var psi = new ProcessStartInfo(Path.Combine(Bin, "small-graph"));
        psi.Environment.Remove("SMALL_GRAPH_HOME");
        if (preset != null) psi.Environment["SMALL_GRAPH_HOME"] = preset;
        var (code, output) = Sh(psi);
        Assert.True(code == 0, output);
        return output;
    }

    private static string[] Files(string root, string dir) =>
        !Directory.Exists(Path.Combine(root, dir)) ? [] :
        [.. Directory.GetFiles(Path.Combine(root, dir), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f)).Order(StringComparer.Ordinal)];

    private static void AssertFactoryRoot(string prefix)
    {
        string[] files = ["factory.yaml", Path.Combine("capacity", "policy.md"),
            .. DefinitionDirs.SelectMany(d => Files(TestEnv.RepoRoot, d))];
        Assert.All(files, f =>
        {
            var installed = Path.Combine(prefix, f);
            Assert.True(File.Exists(installed), $"not installed: {f}");
            Assert.Equal(File.ReadAllBytes(Path.Combine(TestEnv.RepoRoot, f)), File.ReadAllBytes(installed));
        });
    }

    private IEnumerable<(string Link, string Skill)> SkillLinks() =>
        from agent in new[] { ".claude", ".agents" }
        from skill in Skills
        select (Path.Combine(Home, agent, "skills", skill), skill);

    private void AssertSkillLinks(string smallGraphHome) =>
        Assert.All(SkillLinks(), l => Assert.Equal(Path.Combine(smallGraphHome, "skills", l.Skill), new FileInfo(l.Link).LinkTarget));

    [Fact]
    public void Installs_a_byte_identical_factory_root_into_PREFIX()
    {
        Install(At("prefix"));

        AssertFactoryRoot(At("prefix"));
    }

    [Fact]
    public void Reinstalling_replaces_the_definition_dirs_wholesale()
    {
        var prefix = At("prefix");
        Install(prefix);
        string[] stale = [.. DefinitionDirs.Select(d => Path.Combine(prefix, d, "obsolete.yaml")),
            Path.Combine(prefix, "flows", "actions", "obsolete.md"), Path.Combine(prefix, "skills", "gone", "SKILL.md")];
        foreach (var f in stale)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, "stale");
        }
        Directory.CreateDirectory(Path.Combine(prefix, "flows"));
        File.WriteAllText(Path.Combine(prefix, "flows", "code-change-v1.yaml"), "edited");

        Install(prefix);

        Assert.All(stale, f => Assert.False(File.Exists(f), $"stale file survived: {f}"));
        Assert.All(DefinitionDirs, d => Assert.Equal(Files(TestEnv.RepoRoot, d), Files(prefix, d)));
        AssertFactoryRoot(prefix);
    }

    [Theory]
    [InlineData("prefix")]
    [InlineData("relative")]
    public void The_wrapper_defaults_SMALL_GRAPH_HOME_to_the_absolute_PREFIX(string kind)
    {
        Install(kind == "relative" ? "prefix" : At("prefix"));

        Assert.Equal(At("prefix"), WrapperHome());
        Assert.Equal("/elsewhere", WrapperHome(preset: "/elsewhere"));
    }

    [Fact]
    public void With_only_SMALL_GRAPH_HOME_set_PREFIX_defaults_to_it()
    {
        Install(prefix: null, home: At("root"));

        Assert.True(File.Exists(Path.Combine(At("root"), "small-graph")), "binaries were not published into SMALL_GRAPH_HOME");
        AssertFactoryRoot(At("root"));
        Assert.Equal(At("root"), WrapperHome());
        AssertSkillLinks(At("root"));
    }

    [Fact]
    public void With_neither_set_both_default_to_the_user_share_folder()
    {
        Install(prefix: null);

        var share = Path.Combine(Home, ".local", "share", "small-graph");
        AssertFactoryRoot(share);
        Assert.Equal(share, WrapperHome());
        AssertSkillLinks(share);
    }

    [Theory]
    [InlineData("prefix", "prefix/home")]
    [InlineData("outer/prefix", "outer")]
    [InlineData("prefix", "other")]
    public void With_both_set_both_are_used_as_given(string prefix, string smallGraphHome)
    {
        Install(At(prefix), At(smallGraphHome));

        Assert.True(File.Exists(Path.Combine(At(prefix), "small-graph")), "binaries were not published into PREFIX");
        AssertFactoryRoot(At(prefix));
        AssertSkillLinks(At(smallGraphHome));
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("file")]
    [InlineData("file-link")]
    [InlineData("directory-link")]
    [InlineData("dangling-link")]
    public void Links_the_skills_replacing_whatever_file_or_link_was_there(string before)
    {
        Directory.CreateDirectory(At("old-dir"));
        File.WriteAllText(At("old-file"), "old");
        foreach (var (link, _) in SkillLinks())
        {
            if (before == "absent") continue;
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (before == "file") File.WriteAllText(link, "old");
            else if (before == "directory-link") Directory.CreateSymbolicLink(link, At("old-dir"));
            else File.CreateSymbolicLink(link, At(before == "file-link" ? "old-file" : "nowhere"));
        }

        Install(At("prefix"));

        AssertSkillLinks(At("prefix"));
        Assert.Empty(Directory.GetFileSystemEntries(At("old-dir"))); // not linked *inside* the old target
        Assert.Equal("old", File.ReadAllText(At("old-file")));
    }

    [Fact]
    public void Install_script_stays_posix_sh()
    {
        var lines = File.ReadAllLines(Path.Combine(TestEnv.RepoRoot, "scripts", "install.sh"));

        Assert.Equal("#!/bin/sh", lines[0]);
        Assert.Contains("set -eu", lines);
    }

    private static string Doc(params string[] parts) => File.ReadAllText(Path.Combine([TestEnv.RepoRoot, .. parts]));

    [Theory]
    [InlineData("factory-run", new[] { "$SMALL_GRAPH_HOME/flows/code-change-v1.yaml", "$SMALL_GRAPH_HOME/docs/cli.md", "re-run `scripts/install.sh`" })]
    [InlineData("intent", new[] { "$SMALL_GRAPH_HOME/flows/code-change-v1.yaml" })]
    public void Skills_point_at_the_installed_factory_root(string skill, string[] references)
    {
        var text = Doc("skills", skill, "SKILL.md");

        Assert.DoesNotContain("~/dev/small-graph", text);
        Assert.DoesNotContain("dotnet run --project", text);
        Assert.All(references, r => Assert.Contains(r, text));
        // whatever a skill names under the factory root is something install.sh puts there
        Assert.All(Regex.Matches(text, @"\$SMALL_GRAPH_HOME/([\w./-]*\w)").Select(m => m.Groups[1].Value), path =>
        {
            Assert.Contains(path.Split('/')[0], (string[])[.. DefinitionDirs, "factory.yaml", "capacity"]);
            Assert.True(Path.Exists(Path.Combine(TestEnv.RepoRoot, path)), $"{skill} names a file that is not installed: {path}");
        });
    }

    [Fact]
    public void Readme_setup_documents_the_install_managed_skill_links()
    {
        var readme = Doc("README.md");
        var setup = Regex.Match(readme, @"^## Setup.*?(?=^## )", RegexOptions.Multiline | RegexOptions.Singleline).Value;

        Assert.DoesNotContain("the skills expect the repo", readme);
        Assert.DoesNotContain("ln -s", setup);
        Assert.Contains("~/.claude/skills", setup);
        Assert.Contains("~/.agents/skills", setup);
    }

    [Fact]
    public void Readme_removal_removes_the_skill_links()
    {
        var removal = Regex.Match(Doc("README.md"), @"Removing.*?(?=^- \*\*|^## )", RegexOptions.Multiline | RegexOptions.Singleline).Value;

        Assert.All(new[] { ".claude", ".agents" }.SelectMany(a => Skills.Select(s => $"~/{a}/skills/{s}")),
            link => Assert.Contains(link, removal));
    }
}
