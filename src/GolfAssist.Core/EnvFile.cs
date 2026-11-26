namespace GolfAssist.Core;

/// <summary>
/// Loads a git-ignored <c>.env.local</c> into the process environment if a variable is not already set.
/// Secrets stay in that file or in the real environment; they are never written back or logged.
/// </summary>
public static class EnvFile
{
    public static void LoadLocal(string? startDirectory = null)
    {
        foreach (var dir in Walk(startDirectory ?? Directory.GetCurrentDirectory()))
        {
            var path = Path.Combine(dir, ".env.local");
            if (File.Exists(path))
            {
                Load(path);
                return;
            }
        }
    }

    public static void Load(string path)
    {
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            if (key.Length == 0) continue;
            var val = line[(eq + 1)..].Trim();
            if (val.Length >= 2 && ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
                val = val[1..^1];
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                Environment.SetEnvironmentVariable(key, val);
        }
    }

    private static IEnumerable<string> Walk(string start)
    {
        var dir = Path.GetFullPath(start);
        while (true)
        {
            yield return dir;
            var parent = Directory.GetParent(dir);
            if (parent is null) yield break;
            dir = parent.FullName;
        }
    }
}
