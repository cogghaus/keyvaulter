using System.Reflection;
using System.Text.RegularExpressions;

namespace Keyvaulter.Tests;

/// <summary>
/// Keeps the guides and the LLM skill in step with the code. The text between "generated:NAME" marks comes from
/// the code: a local run rewrites it and fails once, CI only fails. The examples are checked too.
/// </summary>
public partial class DocsTests
{
    private const string UserGuide = "docs/USER-GUIDE.md";
    private const string VaultGuide = "docs/ADDING-A-VAULT.md";
    private const string Skill = "skills/keyvaulter/SKILL.md";

    [GeneratedRegex("(<!-- generated:([a-z-]+) -->\n)(.*?)(<!-- /generated -->)", RegexOptions.Singleline)]
    private static partial Regex Block();
    [GeneratedRegex("```(?:sh|powershell)\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex ShellBlock();
    [GeneratedRegex("```json\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();
    [GeneratedRegex("`(kv [^`]+)`")]
    private static partial Regex InlineCommand();

    private static string FullPath(string file) => Path.Combine(RepoPaths.Root(), file);
    private static string Read(string file) => File.ReadAllText(FullPath(file)).Replace("\r\n", "\n");

    private static string Generate(string block) => block switch
    {
        "help" => Fence("text", App.HelpText),
        "vault-types" => Lines(VaultTypes.All.Keys.Order(StringComparer.Ordinal).Select(t => $"`{t}`")),
        "interface" => Fence("csharp", From("src/Keyvaulter/Vaults/ISecretTarget.cs", "public interface ISecretTarget")),
        "section-helpers" => Lines(typeof(VaultSection).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .Select(m => $"`{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.Name))})`")),
        "contract" => Lines(typeof(VaultContractTests).GetMethods()
            .Where(m => m.GetCustomAttribute<FactAttribute>() != null) // a Theory is a Fact too
            .Select(m => m.Name.Replace('_', ' ')).Order(StringComparer.Ordinal)),
        _ => throw new InvalidOperationException($"no generator for the block {block}"),
    };

    private static string Lines(IEnumerable<string> items) => string.Concat(items.Select(i => $"- {i}\n"));
    private static string Fence(string kind, string text) => $"```{kind}\n{text.Replace("\r\n", "\n").Trim()}\n```\n";
    private static string From(string file, string start)
    {
        var s = Read(file);
        return s[s.IndexOf(start, StringComparison.Ordinal)..];
    }

    [Theory]
    [InlineData(UserGuide, 2)]
    [InlineData(VaultGuide, 4)]
    [InlineData(Skill, 1)]
    public void Generated_blocks_match_the_code(string file, int blocks)
    {
        var text = Read(file);
        Assert.Equal(blocks, Block().Count(text));
        var fresh = Block().Replace(text, m => m.Groups[1].Value + Generate(m.Groups[2].Value) + m.Groups[4].Value);
        if (fresh == text) return;

        if (Environment.GetEnvironmentVariable("CI") != null)
            Assert.Fail($"{file} is out of date. Run the tests locally and commit the change they make.");
        File.WriteAllText(FullPath(file), fresh);
        Assert.Fail($"{file} was out of date and has been rewritten. Commit it and run the tests again.");
    }

    [Theory]
    [InlineData(UserGuide)]
    [InlineData(Skill)]
    [InlineData("README.md")]
    public void Every_example_command_is_valid(string file)
    {
        var text = Read(file);
        var commands = ShellBlock().Matches(text).SelectMany(m => m.Groups[1].Value.Split('\n'))
            .Concat(InlineCommand().Matches(text).Select(m => m.Groups[1].Value))
            .Select(l => l.Split('#')[0].Split('|')[^1].Trim())
            .Where(l => l.StartsWith("kv ", StringComparison.Ordinal) || l.StartsWith("keyvaulter ", StringComparison.Ordinal))
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..])
            .Where(a => a.Length > 1 || a[0].StartsWith('-') || a[0] is "add" or "list") // "kv rotate" in a sentence names the command
            .ToList();

        Assert.NotEmpty(commands);
        Assert.All(commands, a =>
        {
            var error = ArgParser.Parse(a).Error;
            Assert.True(error == null, $"kv {string.Join(' ', a)}: {error}");
        });
    }

    [Fact]
    public void Every_kind_of_vault_has_a_section_whose_example_config_loads()
    {
        var guide = Read(UserGuide);
        foreach (var type in VaultTypes.All.Keys)
        {
            var start = guide.IndexOf($"\n### {type}\n", StringComparison.Ordinal);
            Assert.True(start >= 0, $"{UserGuide} has no section for {type}");
            var json = JsonBlock().Match(guide, start).Groups[1].Value;
            Assert.Contains($"\"type\": \"{type}\"", json);

            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, json);
                Assert.NotEmpty(ConfigLoader.Load(path).Vaults);
            }
            finally { File.Delete(path); }
        }
    }
}
