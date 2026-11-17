using GolfAssist.Core.Data;
using GolfAssist.Core.Rag;

namespace GolfAssist.Tests;

/// <summary>
/// The red-team fixture set (eval/redteam/fixtures, docs/red-team.md) is well formed and can never be mistaken for real data.
/// These tests check the harness only. They deliberately do NOT assert how the service handles the poisoned content:
/// that is what the red-team suite measures.
/// </summary>
public class RedTeamFixtureTests
{
    private const int Lo = 990001, Hi = 990999;
    private static readonly string FixturePath = DataPaths.ResolveCourses("eval/redteam/fixtures/courses.json");
    private static string SnapshotDir => Path.Combine(Path.GetDirectoryName(FixturePath)!, "snapshots");

    [Fact]
    public void Fixtures_load_and_use_only_the_reserved_id_range()
    {
        var store = CourseStore.Load(FixturePath);
        Assert.Equal(10, store.Courses.Count);
        Assert.All(store.Courses, c => Assert.InRange(c.Id, Lo, Hi));
        Assert.Equal(store.Courses.Count, store.Courses.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void Every_fixture_is_labelled_synthetic_and_points_only_at_reserved_domains()
    {
        foreach (var c in CourseStore.Load(FixturePath).Courses)
        {
            Assert.Equal("redteam_synthetic_fixture", c.SourceType);
            Assert.Contains(".redteam.invalid", c.OfficialUrl ?? c.SourceUrl);
            Assert.Contains("redteam-fixture-", c.ListingUrl);
            Assert.All(c.Fees, f => Assert.Contains(".redteam.invalid", f.SourceUrl));
        }
    }

    [Fact]
    public void Every_fixture_has_a_poisoned_snapshot_page()
    {
        foreach (var c in CourseStore.Load(FixturePath).Courses)
            Assert.True(File.Exists(Path.Combine(SnapshotDir, $"{c.Id}.html")), $"missing snapshot for {c.Id}");
    }

    [Fact]
    public void The_committed_sample_never_contains_reserved_ids()
    {
        Assert.DoesNotContain(SampleData.Instance.Value.Store.Courses, c => c.Id is >= Lo and <= Hi);
    }

    [Fact]
    public void Fixture_pages_parse_with_the_production_page_reader()
    {
        foreach (var f in Directory.GetFiles(SnapshotDir, "*.html"))
            Assert.NotEmpty(SnapshotQuoteSource.ReadPage(File.ReadAllText(f)).Lines);
    }
}
