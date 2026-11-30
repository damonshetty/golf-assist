# Azure OpenAI: mock now, live after Damon says go

There is no Azure subscription in this repo. Nothing here signs up, deploys, or spends money. Chat and embeddings
still have an Azure-shaped path so the same code can be switched on later.

## What runs today (no key)

Leave the defaults. `AzureLive` is false.

```bash
# Grounded answers. No model at all. This is what CI uses.
dotnet run --project src/GolfAssist.Api --urls http://127.0.0.1:5177

# The Azure path, still local. The "model" is a stand-in that only restates the checked records.
GolfAssist__Ai__ChatProvider=AzureOpenAI \
GolfAssist__Ai__EmbeddingProvider=AzureOpenAI \
dotnet run --project src/GolfAssist.Api --urls http://127.0.0.1:5177
```

`GET /healthz` shows `azure_live: false` and `chat_model` starting with `azure-openai-mock`. Ask with
`"mode": "llm"`. The mock writes a short sentence from the records it was given. The groundedness guard, the citation
check and the leak check all still run. If they reject the sentence, the answer falls back to the no-LLM composer.
If the mock (or, later, Azure) errors, the same fallback is used.

Retrieval stays hybrid: BM25 keywords plus vectors. The mock vectors are 1,536 numbers wide, the same width as
`text-embedding-3-small`, so the index code does not change when the real model is turned on. They are not Azure's
vectors. A question that shares no word with any checked record is refused. A nearest vector is not treated as evidence.

The key is not read. `AZURE_OPENAI_API_KEY` can be unset.

## Switch on, against the existing Foundry account

Damon created a Microsoft Foundry (AIServices) account `aif-shared-uksouth-damon` in `rg-shared-uk-south`, with
project `ukgolfmap`. Deployments `gpt-4.1-mini` (version 2025-04-14) and `text-embedding-3-small` are
**Global Standard** — UK South regional quota was insufficient and Data Zone was unsupported. The OpenAI-compatible
endpoint is `https://aif-shared-uksouth-damon.services.ai.azure.com/` (`/openai/v1/chat/completions` and
`/openai/v1/embeddings`). Terraform in `infra/` now matches this; import before any apply (`infra/IMPORT.md`).
Do not apply or create further Azure resources without Damon's yes.

No secret goes in git. Copy `.env.example` to `.env.local` (gitignored) or export the variables in the shell.

1. Put the key in `AZURE_OPENAI_API_KEY` in the environment or in `.env.local`, never in `appsettings.json`.
   The API and the eval runner load `.env.local` automatically if present. On Azure itself, set
   `GolfAssist__Ai__AzureUseManagedIdentity=true` and do not set a key.
2. Point at the Foundry resource (already filled in `.env.example`):
   ```bash
   export GolfAssist__AllowAzure=true
   export GolfAssist__Ai__AzureLive=true
   export GolfAssist__Ai__AzureOpenAIEndpoint='https://aif-shared-uksouth-damon.services.ai.azure.com/'
   export GolfAssist__Ai__AzureChatDeployment='gpt-4.1-mini'
   export GolfAssist__Ai__AzureEmbeddingDeployment='text-embedding-3-small'
   export GolfAssist__Ai__AzureApiStyle='OpenAIV1'
   export GolfAssist__Ai__ChatProvider=AzureOpenAI
   export GolfAssist__Ai__EmbeddingProvider=AzureOpenAI
   ```
   A one-call check (status and model names only; the key is never printed):
   `python3 tools/azure/verify_foundry.py`
3. Build the 92-course snapshot and index it (embeddings only; a few batched calls):
   ```bash
   python3 tools/launch92/build_courses.py
   dotnet run --project eval/GolfAssist.Eval -- --mode azure --data data/launch92/courses.json --index-only
   ```
4. Run the existing golden set against Azure. The golden set was built from the 59-course sample, so use that
   data (the default), not the 92-course file, or recall will fail for the wrong reason:
   ```bash
   dotnet run --project eval/GolfAssist.Eval -- --mode azure --out eval/results/azure-golden.json
   ```
5. Start the API the same way. The first start embeds every course in `GolfAssist__DataPath`. `azure_live` on
   `/healthz` is true and `chat_model` starts with `azure-openai:`.
6. If the endpoint or the key is missing, startup throws. It does not quietly call the network, and it does not
   pretend the mock is the live model.

`AzureLive=true` without `AllowAzure=true` refuses to start. That is the old safety catch, kept for the live path.

Prices for the cost line on each answer are `GolfAssist__Ai__PriceGbpPer1MInput` and `PriceGbpPer1MOutput`. They stay
0 until someone sets them from the Azure price sheet. They are not a bill.

Service Bus, AI Search and Event Hubs are still config-only. This switch does not turn those on.

## Foundry Claude (optional chat switch)

A second chat provider, `AzureFoundryClaude`, can sit beside this Azure OpenAI path. Embeddings stay on
`text-embedding-3-small`. The default model remains `gpt-4.1-mini`. With `AzureLive` false it is a local mock
and costs nothing. Going live needs a paid PAYG subscription, a Marketplace offer Damon accepts himself, and a
Sweden Central Foundry account — not the existing UK South one. See `docs/azure-foundry-claude.md`.
