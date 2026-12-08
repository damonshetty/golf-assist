using System.Reflection;
using System.Text.RegularExpressions;
using GolfAssist.Core.Rag;

namespace GolfAssist.Tests;

/// <summary>Keeps MODEL_CARD.md and docs/risk-register.md honest: named tests must exist, versions must be current.</summary>
public partial class GovernanceDocsTests
{
    [GeneratedRegex(@"`(?<cls>[A-Z][A-Za-z0-9]*Tests)\.(?<m>[A-Za-z0-9_]+)`")]
    private static partial Regex TestName();

    [Fact]
    public void Risk_register_names_only_tests_that_exist()
    {
        var text = File.ReadAllText(Path.Combine(Repo.Root, "docs/risk-register.md"));
        var names = TestName().Matches(text).Select(m => (Cls: m.Groups["cls"].Value, M: m.Groups["m"].Value)).Distinct().ToList();
        Assert.True(names.Count >= 30, $"expected the register to name at least 30 tests, found {names.Count}");
        var types = typeof(GovernanceDocsTests).Assembly.GetTypes();
        var missing = names.Where(n =>
        {
            var t = types.FirstOrDefault(x => x.Name == n.Cls);
            var method = t?.GetMethod(n.M, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);
            return method == null || !method.GetCustomAttributes().Any(a => a is Xunit.FactAttribute);
        }).Select(n => $"{n.Cls}.{n.M}").ToList();
        Assert.True(missing.Count == 0, "Not a test in GolfAssist.Tests: " + string.Join(", ", missing));
    }

    [Fact]
    public void Risk_register_rows_each_name_a_control_and_an_enforcing_check()
    {
        var rows = File.ReadAllLines(Path.Combine(Repo.Root, "docs/risk-register.md")).Where(l => Regex.IsMatch(l, @"^\| R\d+ \|")).ToList();
        Assert.True(rows.Count >= 15);
        foreach (var row in rows)
        {
            var cells = row.Split('|', StringSplitOptions.TrimEntries).Where(c => c.Length > 0).ToArray();
            Assert.Equal(5, cells.Length);
            Assert.False(string.IsNullOrWhiteSpace(cells[3]), $"{cells[0]} has no control");
            Assert.True(TestName().IsMatch(cells[4]) || cells[4].Contains("CI", StringComparison.Ordinal), $"{cells[0]} has no enforcing test or CI gate");
        }
    }

    [Fact]
    public void Model_card_states_the_active_prompt_version_and_its_settings()
    {
        var card = File.ReadAllText(Path.Combine(Repo.Root, "MODEL_CARD.md"));
        var p = PromptRegistry.Default;
        Assert.Contains($"`{p.Version}`", card);
        Assert.Contains($"temperature {p.Settings.Temperature}", card);
        Assert.Contains($"up to {p.Settings.MaxOutputTokens} output tokens", card);
        Assert.Contains($"up to {p.Settings.MaxRecords} records", card);
        foreach (var section in new[] { "## Intended use", "## Out of scope", "## Data and licences", "## Evaluation results", "## Limits" })
            Assert.Contains(section, card);
        Assert.Contains("Open Government Licence v3.0", card);
    }
}
