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

## Switch on, after Damon approves a subscription

Do this only when there is a real Azure OpenAI resource (gpt-4.1-mini and text-embedding-3-small, UK South is the
plan in `infra/`). No secret goes in a file or in git.

1. Create the resource and the two deployments outside this repo. Note the endpoint, for example
   `https://YOUR-NAME.openai.azure.com/`.
2. Put the key in the environment for the process, not in `appsettings.json`:
   `export AZURE_OPENAI_API_KEY='...'` 
   Or, on Azure itself, set `GolfAssist__Ai__AzureUseManagedIdentity=true` and do not set a key. The app then asks
   for a token for `https://cognitiveservices.azure.com/.default`.
3. Point at the resource:
   ```bash
   export GolfAssist__AllowAzure=true
   export GolfAssist__Ai__AzureLive=true
   export GolfAssist__Ai__AzureOpenAIEndpoint='https://YOUR-NAME.openai.azure.com/'
   export GolfAssist__Ai__AzureChatDeployment='gpt-4.1-mini'
   export GolfAssist__Ai__AzureEmbeddingDeployment='text-embedding-3-small'
   export GolfAssist__Ai__ChatProvider=AzureOpenAI
   export GolfAssist__Ai__EmbeddingProvider=AzureOpenAI
   ```
4. Start the API. The first start embeds every course. That is the spend. `azure_live` on `/healthz` is true and
   `chat_model` starts with `azure-openai:`.
5. If the endpoint or the key is missing, startup throws. It does not quietly call the network, and it does not
   pretend the mock is the live model.

`AzureLive=true` without `AllowAzure=true` refuses to start. That is the old safety catch, kept for the live path.

Prices for the cost line on each answer are `GolfAssist__Ai__PriceGbpPer1MInput` and `PriceGbpPer1MOutput`. They stay
0 until someone sets them from the Azure price sheet. They are not a bill.

Service Bus, AI Search and Event Hubs are still config-only. This switch does not turn those on.
