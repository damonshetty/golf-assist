using GolfAssist.Core.Data;
using GolfAssist.Core.Geo;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Search;

namespace GolfAssist.Tests;

/// <summary>Loads the committed ~60-course sample fixture once (real records from the test site export).</summary>
public sealed class SampleData
{
    public static readonly Lazy<SampleData> Instance = new(() => new SampleData());
    public string CoursesPath { get; } = DataPaths.ResolveCourses("data/sample/courses.sample.json");
    public string? GeoPath { get; } = DataPaths.ResolveGeo(null);
    public CourseStore Store { get; }
    public LocalGeocoder Geocoder { get; }
    public CourseSearchService Search { get; }

    private SampleData()
    {
        Store = CourseStore.Load(CoursesPath);
        Geocoder = new LocalGeocoder(Store, GeoPath);
        Search = new CourseSearchService(Store, Geocoder);
    }

    public static Course Find(string name) => Instance.Value.Store.Courses.Single(c => c.Name == name);

    public static async Task<AnswerService> AnswersAsync(Microsoft.Extensions.AI.IChatClient? chat = null)
    {
        var s = Instance.Value;
        var store = CourseStore.Load(s.CoursesPath); // own copy: some tests mutate the store
        var geo = new LocalGeocoder(store, s.GeoPath);
        var index = new CourseIndex(new HashingEmbeddingGenerator(), new InMemoryVectorStore());
        await index.BuildAsync(store.Courses);
        return new AnswerService(store, new CourseSearchService(store, geo), index, new QueryParser(store, geo), chat);
    }
}

public static class Make
{
    public static Course Course(int id, params Fee[] fees) => new()
    {
        Id = id, Name = $"Test Course {id}", ListingUrl = $"https://dir.test/places/{id}/", OfficialUrl = $"https://club{id}.test/",
        Holes = [18], Types = ["Golf courses"], Town = "Testtown", County = "Testshire", Lat = 53.5, Lng = -2.6, Fees = fees,
        VisitorPolicy = new VisitorPolicy { Access = "visitors_welcome" },
    };

    public static Fee Fee(decimal gbp, bool rechecked, string kind = "eighteen_hole", bool seasonEnded = false) => new()
    {
        Gbp = gbp, IsHandRechecked = rechecked, Kind = kind, SeasonEnded = seasonEnded, CheckedOn = "2026-11-02", SourceUrl = "https://club.test/fees",
    };
}
