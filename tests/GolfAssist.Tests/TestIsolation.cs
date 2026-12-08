using System.Runtime.CompilerServices;

namespace GolfAssist.Tests;

/// <summary>
/// The box (and Azure demo shells) may export GolfAssist__* and AZURE_OPENAI_* variables.
/// Those would otherwise leak into WebApplicationFactory tests and turn on a live chat model.
/// </summary>
internal static class TestIsolation
{
    [ModuleInitializer]
    internal static void ClearHostAiEnvironment()
    {
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = (string)entry.Key;
            if (key.StartsWith("GolfAssist__", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("AZURE_OPENAI", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("AZURE_FOUNDRY_CLAUDE", StringComparison.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable(key, null);
        }
    }
}
