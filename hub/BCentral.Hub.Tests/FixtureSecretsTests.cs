using System.Text.RegularExpressions;
using Xunit;

namespace BCentral.Hub.Tests;

// tasks/CONVENTIONS.md "Secrets", SECURITY.md (P4-20): a fake token, key or secret in a fixture, a
// test or an example says so. The rule walks the fixture and example folders of the repository and
// reads every value assigned to a key named token, apiKey or secret, or ending in _TOKEN / _KEY —
// in JSON, YAML, C#, TypeScript, Python and env files alike — and every one of them must contain
// "not-real". The rule is a regex over lines, deterministic and language-blind on purpose: a value
// that merely looks random is what gitleaks catches; this test catches a readable one that was
// not marked.
public sealed class FixtureSecretsTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Fixtures.ContractDirectory, ".."));

    // The folders the task names; under app/src only the test files count.
    private static readonly (string Folder, string? Suffix)[] Folders =
    [
        ("box/agent/golden", null),
        ("contract/examples", null),
        ("hub/BCentral.Hub.Tests", null),
        ("app/src", ".test.ts"),
        ("e2e", null),
    ];

    // Build output and tool output, never fixtures.
    private static readonly string[] SkippedDirectories = ["node_modules", "bin", "obj", "test-results", "playwright-report", ".certs"];

    // The key: one of the three names, or anything ending in _TOKEN or _KEY, case-insensitive.
    private const string KeyPattern = @"(?<key>token|apikey|secret|[A-Za-z0-9_]*_(?:token|key))";

    // A quoted value anywhere on a line — the key bare, quoted or in a C# indexer, the assignment a
    // colon, an equals sign or an arrow — which covers the JSON, Python, YAML, C# and TypeScript
    // shapes alike. The key may not be the tail of a longer word (certToken is not token).
    private static readonly Regex Quoted = new(
        @"(?<![A-Za-z0-9_-])" + KeyPattern + @"[""']?\]?\s*(?::|=|=>)\s*(?<value>""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*')",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A bare value when the line is nothing but the assignment, as in an env file or a YAML file.
    // Anchored at the line's start, so prose and code never match.
    private static readonly Regex Bare = new(
        @"^\s*(?:export\s+)?" + KeyPattern + @"\s*[:=]\s*(?<value>[^\s""'#]\S*)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record Assignment(string File, int Line, string Key, string Value);

    private static IEnumerable<string> Files(string folder, string? suffix)
    {
        var start = Path.Combine(Root, folder);
        Assert.True(Directory.Exists(start), $"{folder} is missing under {Root}");
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.GetDirectories(directory))
            {
                if (!SkippedDirectories.Contains(Path.GetFileName(child)))
                {
                    pending.Push(child);
                }
            }
            foreach (var file in Directory.GetFiles(directory))
            {
                if (suffix is null || file.EndsWith(suffix, StringComparison.Ordinal))
                {
                    yield return file;
                }
            }
        }
    }

    private static List<Assignment> Assignments()
    {
        var found = new List<Assignment>();
        foreach (var (folder, suffix) in Folders)
        {
            foreach (var file in Files(folder, suffix))
            {
                var relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    foreach (Match match in Quoted.Matches(lines[i]))
                    {
                        found.Add(new Assignment(relative, i + 1, match.Groups["key"].Value, match.Groups["value"].Value));
                    }
                    var bare = Bare.Match(lines[i]);
                    if (bare.Success)
                    {
                        found.Add(new Assignment(relative, i + 1, bare.Groups["key"].Value, bare.Groups["value"].Value));
                    }
                }
            }
        }
        return found;
    }

    [Fact]
    public void Every_token_key_or_secret_in_the_fixtures_and_examples_says_not_real()
    {
        var assignments = Assignments();
        var offending = assignments.Where(a => !a.Value.Contains("not-real", StringComparison.Ordinal)).ToList();
        Assert.True(
            offending.Count == 0,
            "a token, key or secret in a fixture does not say not-real (tasks/CONVENTIONS.md, Secrets):\n"
            + string.Join("\n", offending.Select(a => $"  {a.File}:{a.Line}: {a.Key} = {a.Value}")));
    }

    [Fact]
    public void The_rule_finds_the_fixtures_it_is_written_for()
    {
        // A regex that matched nothing would pass the rule above by default; the fixtures the
        // 2026-12-07 renaming touched are the floor.
        var assignments = Assignments();
        Assert.True(assignments.Count >= 7, $"{assignments.Count} assignments found");
        Assert.Contains(assignments, a => a.File == "box/agent/golden/box.env.golden" && a.Key == "DESEC_TOKEN");
        Assert.Contains(assignments, a => a.File == "hub/BCentral.Hub.Tests/Http/BoxTests.cs" && a.Key == "token");
        Assert.Contains(assignments, a => a.File == "app/src/sync/box.test.ts" && a.Key == "token");
    }

    // This file lies in a walked folder, so every value below says not-real too.
    [Theory]
    [InlineData("\"token\": \"x-not-real\"", "token", "\"x-not-real\"")]
    [InlineData("  [\"token\"] = \"x-not-real\",", "token", "\"x-not-real\"")]
    [InlineData("certificate: { provider: 'desec', token: 'x-not-real' }", "token", "'x-not-real'")]
    [InlineData("DESEC_TOKEN=x-not-real", "DESEC_TOKEN", "x-not-real")]
    [InlineData("export CLOUDFLARE_DNS_API_TOKEN=\"x-not-real\"", "CLOUDFLARE_DNS_API_TOKEN", "\"x-not-real\"")]
    [InlineData("  apiKey: \"x-not-real\"", "apiKey", "\"x-not-real\"")]
    [InlineData("const HANS_KEY = \"7a-not-real\".repeat(32);", "HANS_KEY", "\"7a-not-real\"")]
    [InlineData("secret: x-not-real", "secret", "x-not-real")]
    public void The_rule_reads_the_shapes_the_fixtures_are_written_in(string line, string key, string value)
    {
        var quoted = Quoted.Match(line);
        var bare = Bare.Match(line);
        var match = quoted.Success ? quoted : bare;
        Assert.True(match.Success, line);
        Assert.Equal(key, match.Groups["key"].Value);
        Assert.Equal(value, match.Groups["value"].Value);
    }

    [Theory]
    [InlineData("// A new provider without a token: no token.")]
    [InlineData("const secret = generateSecret((max) => {")]
    [InlineData("expect(page).toContain('data-secret=\"passphrase\"');")]
    [InlineData("certToken: \"abc\"")]
    [InlineData("publicKey: \"7a7a\"")]
    [InlineData("BCENTRAL_ADMIN_PASSWORD_HASH: abc")]
    public void The_rule_leaves_prose_code_and_other_keys_alone(string line)
    {
        Assert.False(Quoted.IsMatch(line), line);
        Assert.False(Bare.IsMatch(line), line);
    }
}
