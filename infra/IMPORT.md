# Importing the Azure resources Damon already created

Do not run `terraform plan` or `terraform apply` against Azure until this import is done and Damon has said yes. `terraform validate` (no backend, no credentials) is safe and is what CI runs.

Replace `SUB` with the subscription id of **Azure subscription 1** (Free Trial). The id is not a secret, but it is not in this repo.

From `infra/`, after `terraform init`:

```bash
# Shared resource group (already exists)
terraform import azurerm_resource_group.shared /subscriptions/SUB/resourceGroups/rg-shared-uk-south

# Foundry (AIServices) account
terraform import 'azurerm_cognitive_account.foundry[0]' /subscriptions/SUB/resourceGroups/rg-shared-uk-south/providers/Microsoft.CognitiveServices/accounts/aif-shared-uksouth-damon

# Foundry project
# Confirm the exact resource id in the portal if this path is rejected:
#   /subscriptions/SUB/resourceGroups/rg-shared-uk-south/providers/Microsoft.CognitiveServices/accounts/aif-shared-uksouth-damon/projects/ukgolfmap
terraform import 'azurerm_cognitive_account_project.ukgolfmap[0]' /subscriptions/SUB/resourceGroups/rg-shared-uk-south/providers/Microsoft.CognitiveServices/accounts/aif-shared-uksouth-damon/projects/ukgolfmap

# Global Standard deployments
terraform import 'azurerm_cognitive_deployment.chat[0]' /subscriptions/SUB/resourceGroups/rg-shared-uk-south/providers/Microsoft.CognitiveServices/accounts/aif-shared-uksouth-damon/deployments/gpt-4.1-mini
terraform import 'azurerm_cognitive_deployment.embed[0]' /subscriptions/SUB/resourceGroups/rg-shared-uk-south/providers/Microsoft.CognitiveServices/accounts/aif-shared-uksouth-damon/deployments/text-embedding-3-small

# Subscription budget (£10, alerts at 50/80/100% to you@example.com)
terraform import 'azurerm_consumption_budget_subscription.monthly[0]' /subscriptions/SUB/providers/Microsoft.Consumption/budgets/ukgolfmap-monthly
```

After import, run `terraform plan` (only when Damon has said yes) and expect drift to be small. Likely adjustments:

- `openai_chat_capacity` / `openai_embedding_capacity` if the portal TPM is 20K rather than 10K.
- `budget_start_date` if the portal budget did not start on the first of December 2026.
- A system-assigned identity on the Foundry account or project, if the portal resource does not have one yet. Do not add an identity on apply unless Damon agrees.
- The `Microsoft.DefaultV2` RAI policy name, if the portal uses a slightly different id.

Do **not** import or apply the site resource group `rg-ukgolfmap-uk-south`, Container Apps, Search, Service Bus, or Key Vault — those have not been created.

The OpenAI-compatible inference endpoint is `https://aif-shared-uksouth-damon.services.ai.azure.com/` (`/openai/v1/` for chat and embeddings). Global Standard was used because UK South regional quota was insufficient and Data Zone was unsupported.

## Optional Sweden Central Claude account

`enable_claude_foundry` defaults to **false**. Do not plan or apply it until the Free Trial has been converted to
paid pay-as-you-go, Damon has accepted the Claude Marketplace offer, and he has said yes. That apply creates a new
resource group and Foundry account; it is not an import of something that already exists. Leave `use_claude_chat`
false until the comparison eval has been reviewed, so the Container App keeps `gpt-4.1-mini`.

## Optional daytime keep-warm

`daytime_warm` defaults to **false**. Applying this stack unchanged does not add a scale rule, so the app stays at minimum 0 and maximum 2 with Azure's implicit HTTP rule. Do not import or apply the site Container App until Damon has said yes. To turn the 07:00–23:00 London rule on for the live app, use the Cloud Shell steps in [docs/azure-keep-warm.md](../docs/azure-keep-warm.md) rather than applying the whole site stack.
