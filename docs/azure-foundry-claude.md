# Foundry Claude: mock now, live only after Damon says go

Nothing here signs up, deploys, accepts Azure Marketplace terms, or spends money. `ChatProvider=AzureFoundryClaude`
with `AzureLive` false (the default) uses a local stand-in, the same way Azure OpenAI does.

## What runs today (no key, no spend)

```bash
# Foundry Claude path, still local. The "model" restates the checked records as JSON.
GolfAssist__Ai__ChatProvider=AzureFoundryClaude \
dotnet run --project src/GolfAssist.Api --urls http://127.0.0.1:5177
```

`GET /healthz` shows `chat_model` starting with `azure-foundry-claude-mock:` and `azure_chat: AzureFoundryClaude`.
Ask with `"mode": "llm"`. The answer's `about` object (and the top-level `model_id`, `prompt_version` and
`prompt_sha256`) name this mock, the active prompt version and its hash, the same way an Azure OpenAI mock answer does.
Embeddings stay on whatever `EmbeddingProvider` is set to; leave them on the existing
`text-embedding-3-small` (or the local hashing mock) — this switch is chat only.

The default chat provider is unchanged: grounded `None` in CI, and `gpt-4.1-mini` when Azure OpenAI is enabled.

A side-by-side comparison of the two mocks, with the same report shape a live comparison would use:

```bash
dotnet run --project eval/GolfAssist.Eval -- --mode compare-fake --out eval/results/compare-fake.json
```

That command does not call Azure.

## Switching on later (spend; needs Damon's yes)

Claude cannot be deployed on the existing UK South Foundry account
(`aif-shared-uksouth-damon`). Microsoft's region table lists Europe Global Standard for Claude in
**Sweden Central** only. Free Trial subscriptions cannot subscribe to the Claude Marketplace offer.

When Damon is ready:

1. Convert **Azure subscription 1** from Free Trial to a paid pay-as-you-go subscription. Marketplace usage may
   charge the card, not remaining credits.
2. In Azure Marketplace or the Foundry catalog, accept the **Claude Platform on Foundry** offer himself. Do not
   accept terms from this repo or from an agent.
3. Import existing UK South resources if that has not been done (`infra/IMPORT.md`), then apply **only** the
   Sweden Central account, with the flag off for the chat switch:
   ```bash
   # plan/apply only after Damon has said yes. This is the later step, not CI.
   terraform apply -var='enable_claude_foundry=true' -var='use_claude_chat=false'
   ```
4. Confirm the `claude-haiku-5-5` (version 1, Global Standard) deployment exists, then point the app at it
   (environment or a later apply with `use_claude_chat=true`). Leave embeddings on the UK South account:
   ```bash
   export GolfAssist__AllowAzure=true
   export GolfAssist__Ai__AzureLive=true
   export GolfAssist__Ai__ChatProvider=AzureFoundryClaude
   export GolfAssist__Ai__AzureClaudeEndpoint='https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic'
   export GolfAssist__Ai__AzureClaudeDeployment='claude-haiku-5-5'
   export GolfAssist__Ai__EmbeddingProvider=AzureOpenAI
   export GolfAssist__Ai__AzureOpenAIEndpoint='https://aif-shared-uksouth-damon.services.ai.azure.com/'
   export GolfAssist__Ai__AzureEmbeddingDeployment='text-embedding-3-small'
   # Key in the environment only, never in git:
   export AZURE_FOUNDRY_CLAUDE_API_KEY='...'
   # Or, on Azure, GolfAssist__Ai__AzureUseManagedIdentity=true
   # Entra scope for Claude is https://ai.azure.com/.default
   ```
5. Run a live comparison only after he has said yes to spend:
   `dotnet run --project eval/GolfAssist.Eval -- --mode azure` and `--mode claude`, then compare groundedness,
   latency and cost.

The live client calls `POST {endpoint}/v1/messages` with `anthropic-version: 2023-06-01`. It is not the OpenAI-compatible
chat completions URL. Prices used on the per-answer cost line are `ModelPrice.AzureClaudeHaiku55Global`
(£0.0752 / £0.3759 per 1M in/out, from Anthropic's $0.10 / $0.50 list rates at the same FX as gpt-4.1-mini).
Override with `GolfAssist__Ai__PriceGbpPer1MInput` / `Output` if the sheet changes.

Docs: [Claude in Foundry](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/how-to/use-foundry-models-claude),
[region availability](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/models-from-partners),
[CCU billing](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/claude-models-billing).

## Why fallback, not routing

This is failover, not a model router. Every question still starts on the primary chat
model (`ChatProvider`, default `gpt-4.1-mini`). Claude is tried only when that primary
call fails for a *transient* reason (timeout, 429, 5xx, or a network error), and only
once. Validation errors and content-filter blocks are not retried on the other model:
we do not shop for a model that will say yes after a safety or schema refusal, and a
single attempt avoids a retry storm when both providers are unhealthy. The text that
comes back, from either model, still has to pass the same groundedness guard before
it is served. `GolfAssist:Ai:FallbackChatProvider` is off (`None`) by default.

Each activity event records which model answered (`model_id`) and whether the fallback
was used (`used_fallback`). `/dashboard` shows a 24-hour fallback count. Logs record a
short reason code (`timeout`, `rate_limit`, `server_error`, `network`, `circuit_open`,
`validation`, `content_filter`, `client_error`, `cancelled`) and never the exception
message or a key.

