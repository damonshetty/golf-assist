using Azure.Identity;
using Azure.Messaging.EventHubs.Producer;
using Azure.Messaging.ServiceBus;
using GolfAssist.Core;
using GolfAssist.Core.Data;
using GolfAssist.Core.Events;
using GolfAssist.Core.Geo;
using GolfAssist.Core.Messaging;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Reports;
using GolfAssist.Core.Search;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OllamaSharp;

namespace GolfAssist.Providers;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers data, search, RAG, messaging and events. Providers are chosen by configuration.</summary>
    public static IServiceCollection AddGolfAssist(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection(GolfAssistOptions.Section);
        services.Configure<GolfAssistOptions>(section);
        var o = section.Get<GolfAssistOptions>() ?? new GolfAssistOptions();
        void RequireAzure(string what) { if (!o.AllowAzure) throw new AzureNotEnabledException(what); }

        var dataPath = DataPaths.ResolveCourses(o.DataPath);
        services.AddSingleton(_ => CourseStore.Load(dataPath, o.ListingBaseUrl));
        services.AddSingleton<IGeocoder>(sp => new LocalGeocoder(sp.GetRequiredService<CourseStore>(), DataPaths.ResolveGeo(o.GeoPath)));
        services.AddSingleton<CourseSearchService>();
        services.AddSingleton<QueryParser>();
        services.AddSingleton(TimeProvider.System);

        // Embeddings
        switch (o.Ai.EmbeddingProvider)
        {
            case "Ollama":
                services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ =>
                    new OllamaApiClient(new Uri(o.Ai.OllamaEndpoint), o.Ai.OllamaEmbeddingModel));
                break;
            case "AzureOpenAI":
                if (o.Ai.AzureLive) RequireAzure("Azure OpenAI embeddings");
                services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ => AzureOpenAIFactory.Embeddings(o.Ai));
                break;
            default:
                services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ => new HashingEmbeddingGenerator());
                break;
        }
        // Vector store
        if (o.Ai.VectorStore == "AzureAISearch")
        {
            RequireAzure("Azure AI Search");
            services.AddSingleton<IVectorStore>(_ => new AzureAISearchVectorStoreStub(o.Ai.AzureSearchEndpoint, o.Ai.AzureSearchIndex));
        }
        else services.AddSingleton<IVectorStore, InMemoryVectorStore>();
        services.AddSingleton<CourseIndex>();
        services.AddSingleton(_ => new GolfAssist.Mcp.McpCallBudget(Math.Max(1, o.Mcp.PerMinute)));

        // Chat (optional: None = grounded no-LLM answers only)
        if (!string.Equals(o.Ai.ChatProvider, "None", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(o.Ai.ChatProvider))
        {
            if (NeedsAzure(o.Ai.ChatProvider) && o.Ai.AzureLive) RequireAzure(o.Ai.ChatProvider + " chat");
            var fallbackName = o.Ai.FallbackChatProvider;
            var useFallback = !string.IsNullOrWhiteSpace(fallbackName)
                && !string.Equals(fallbackName, "None", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(fallbackName, o.Ai.ChatProvider, StringComparison.OrdinalIgnoreCase);
            if (useFallback && NeedsAzure(fallbackName) && o.Ai.AzureLive) RequireAzure(fallbackName + " fallback chat");
            services.AddSingleton<IChatClient>(sp =>
            {
                IChatClient primary = BuildChatClient(o.Ai.ChatProvider, o.Ai);
                if (!useFallback) return primary;
                var fallback = BuildChatClient(fallbackName, o.Ai);
                return new FallbackChatClient(primary, fallback, sp.GetService<ILogger<FallbackChatClient>>());
            });
        }
        // Resolved now, so an unknown GolfAssist:Ai:PromptVersion (a rollback typo) stops start-up.
        var prompt = GolfAssist.Core.Rag.PromptRegistry.Get(o.Ai.PromptVersion);
        services.AddSingleton(sp => new AnswerService(
            sp.GetRequiredService<CourseStore>(), sp.GetRequiredService<CourseSearchService>(), sp.GetRequiredService<CourseIndex>(),
            sp.GetRequiredService<QueryParser>(), sp.GetService<IChatClient>(), sp.GetService<ILogger<AnswerService>>(),
            GolfAssist.Core.Observability.ModelPrice.FromConfig(o.Ai),
            !string.IsNullOrWhiteSpace(o.EvidenceSnapshotsPath) && Directory.Exists(o.EvidenceSnapshotsPath) ? new SnapshotQuoteSource(o.EvidenceSnapshotsPath) : null)
        { ModelTimeoutSeconds = Math.Max(1, o.Ai.ModelTimeoutSeconds), Prompt = prompt });

        // Messaging
        var qo = new QueueOptions
        {
            MaxDeliveryCount = o.Messaging.MaxDeliveryCount,
            BaseBackoff = TimeSpan.FromSeconds(o.Messaging.BaseBackoffSeconds),
            MaxBackoff = TimeSpan.FromSeconds(o.Messaging.MaxBackoffSeconds),
        };
        services.AddSingleton(qo);
        if (o.Messaging.Provider == "AzureServiceBus")
        {
            RequireAzure("Azure Service Bus");
            services.AddSingleton<IMessageQueue>(_ => new ServiceBusMessageQueue(
                new ServiceBusClient(o.Messaging.ServiceBusNamespace, new DefaultAzureCredential()), qo));
        }
        else services.AddSingleton<IMessageQueue>(sp => new InMemoryMessageQueue(qo, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICourseSource>(_ => new JsonFileCourseSource(dataPath));
        services.AddSingleton<ISuggestionStore, InMemorySuggestionStore>();
        services.AddHttpClient<IOfficialSiteFetcher, PoliteFetcher>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<IMessageHandler, ReindexHandler>();
        services.AddSingleton<IMessageHandler>(sp => new ReportChangeHandler(
            sp.GetRequiredService<CourseStore>(), sp.GetRequiredService<IOfficialSiteFetcher>(), sp.GetRequiredService<ISuggestionStore>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<QueueProcessor>();

        // Activity events (off by default; demos only)
        if (!o.Events.Enabled)
        {
            services.AddSingleton<NullEventStream>();
            services.AddSingleton<IEventStream>(sp => sp.GetRequiredService<NullEventStream>());
            services.AddSingleton<IEventReader>(sp => sp.GetRequiredService<NullEventStream>());
        }
        else if (o.Events.Provider == "AzureEventHubs")
        {
            RequireAzure("Azure Event Hubs");
            services.AddSingleton<LocalEventStream>(_ => new LocalEventStream());
            services.AddSingleton<IEventStream>(_ => new EventHubsEventStream(
                new EventHubProducerClient(o.Events.EventHubsNamespace, o.Events.EventHubName, new DefaultAzureCredential())));
            services.AddSingleton<IEventReader>(sp => sp.GetRequiredService<LocalEventStream>()); // dashboard: Stream Analytics later
        }
        else
        {
            services.AddSingleton(_ => new LocalEventStream(10_000, o.Events.FilePath, o.Events.StoreText));
            services.AddSingleton<IEventStream>(sp => sp.GetRequiredService<LocalEventStream>());
            services.AddSingleton<IEventReader>(sp => sp.GetRequiredService<LocalEventStream>());
        }
        return services;
    }

    /// <summary>Builds the retrieval index from the loaded courses. Call once at start-up.</summary>
    public static async Task WarmUpGolfAssistAsync(this IServiceProvider sp, CancellationToken ct = default)
    {
        var index = sp.GetRequiredService<CourseIndex>();
        if (index.Count == 0) await index.BuildAsync(sp.GetRequiredService<CourseStore>().Courses, ct);
    }

    static bool NeedsAzure(string provider) =>
        provider is "AzureOpenAI" or "AzureFoundryClaude";

    static IChatClient BuildChatClient(string provider, AiOptions ai)
    {
        IChatClient chat = provider switch
        {
            "Ollama" => new OllamaApiClient(new Uri(ai.OllamaEndpoint), ai.OllamaChatModel),
            "AzureOpenAI" => AzureOpenAIFactory.Chat(ai),
            "AzureFoundryClaude" => FoundryClaudeFactory.Chat(ai),
            _ => throw new InvalidOperationException($"Unknown chat provider '{provider}'."),
        };
        var wrapBreaker = ai.ModelBreakerFailures > 0 && (provider == "Ollama" || ai.AzureLive);
        return wrapBreaker
            ? new CircuitBreakerChatClient(chat, ai.ModelBreakerFailures, TimeSpan.FromSeconds(ai.ModelBreakerOpenSeconds))
            : chat;
    }
}
