using GolfAssist.Providers;

namespace GolfAssist.Tests;

public class AzureOpenAIEndpointTests
{
    const string Foundry = "https://aif-shared-uksouth-damon.services.ai.azure.com/";
    const string Classic = "https://oai-golfassist.openai.azure.com/";

    [Fact]
    public void Auto_uses_v1_on_Foundry_host()
    {
        Assert.True(AzureOpenAIEndpoints.UseOpenAIV1(Foundry, "Auto"));
        Assert.Equal(
            "https://aif-shared-uksouth-damon.services.ai.azure.com/openai/v1/chat/completions",
            AzureOpenAIEndpoints.ChatUrl(Foundry, "gpt-4.1-mini", "2024-10-21", "Auto"));
        Assert.Equal(
            "https://aif-shared-uksouth-damon.services.ai.azure.com/openai/v1/embeddings",
            AzureOpenAIEndpoints.EmbeddingsUrl(Foundry, "text-embedding-3-small", "2024-10-21", "Auto"));
    }

    [Fact]
    public void Auto_uses_deployments_on_classic_host()
    {
        Assert.False(AzureOpenAIEndpoints.UseOpenAIV1(Classic, "Auto"));
        Assert.Contains("/openai/deployments/gpt-4.1-mini/chat/completions?api-version=", AzureOpenAIEndpoints.ChatUrl(Classic, "gpt-4.1-mini", "2024-10-21", "Auto"));
    }

    [Fact]
    public void OpenAIV1_and_Deployments_override_the_host()
    {
        Assert.True(AzureOpenAIEndpoints.UseOpenAIV1(Classic, "OpenAIV1"));
        Assert.False(AzureOpenAIEndpoints.UseOpenAIV1(Foundry, "Deployments"));
    }
}
