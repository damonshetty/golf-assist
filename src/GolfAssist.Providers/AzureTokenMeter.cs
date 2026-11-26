namespace GolfAssist.Providers;

/// <summary>Process-wide counts from live Azure calls. No payloads or secrets. Used by the eval runner to report cost.</summary>
public static class AzureTokenMeter
{
    private static long _chatInput, _chatOutput, _embed, _chatCalls, _embedCalls, _retries;

    public static void AddChat(long input, long output)
    {
        Interlocked.Add(ref _chatInput, input);
        Interlocked.Add(ref _chatOutput, output);
        Interlocked.Increment(ref _chatCalls);
    }

    public static void AddEmbeddings(long tokens)
    {
        Interlocked.Add(ref _embed, tokens);
        Interlocked.Increment(ref _embedCalls);
    }

    public static void AddRetry() => Interlocked.Increment(ref _retries);

    public static Snapshot Take() => new(
        Interlocked.Read(ref _chatCalls), Interlocked.Read(ref _chatInput), Interlocked.Read(ref _chatOutput),
        Interlocked.Read(ref _embedCalls), Interlocked.Read(ref _embed), Interlocked.Read(ref _retries));

    public readonly record struct Snapshot(long ChatCalls, long ChatInputTokens, long ChatOutputTokens, long EmbeddingCalls, long EmbeddingTokens, long Retries);
}
