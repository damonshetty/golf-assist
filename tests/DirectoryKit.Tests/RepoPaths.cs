namespace DirectoryKit.Tests;

internal static class RepoPaths
{
    public static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "GolfAssist.slnx"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
        }
    }
    public static string Data(params string[] p) => Path.Combine([Root, "data", .. p]);
}
