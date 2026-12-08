variable "subscription_id" {
  description = "Azure subscription id (Phase 1). Not a secret, but never committed with a real value."
  type        = string
  default     = "00000000-0000-0000-0000-000000000000"
}

variable "location" {
  description = "Azure region for the resource groups. Model deployments are Global Standard, hosted in this account in UK South."
  type        = string
  default     = "uksouth"
}

variable "prefix" {
  description = "Short name prefix for site-specific resources (Container Apps, Search, Service Bus)."
  type        = string
  default     = "golfassist"
}

variable "shared_resource_group_name" {
  description = "Existing shared resource group that holds the Foundry account."
  type        = string
  default     = "rg-shared-uk-south"
}

variable "site_resource_group_name" {
  description = "Resource group for Golf Assist site resources. Not created yet."
  type        = string
  default     = "rg-ukgolfmap-uk-south"
}

variable "foundry_account_name" {
  description = "Microsoft Foundry (AIServices) account name and custom subdomain."
  type        = string
  default     = "aif-shared-uksouth-damon"
}

variable "foundry_project_name" {
  description = "Foundry project under the shared account."
  type        = string
  default     = "ukgolfmap"
}

variable "foundry_rai_policy_name" {
  description = "Content filter policy on the model deployments (DefaultV2 in the portal)."
  type        = string
  default     = "Microsoft.DefaultV2"
}

variable "subscription_budget_name" {
  description = "Existing subscription budget name (already created in the portal)."
  type        = string
  default     = "ukgolfmap-monthly"
}

variable "container_image" {
  description = "Container image for the API (built by CI and pushed to GHCR or ACR in Phase 1)."
  type        = string
  default     = "ghcr.io/damonshetty/golf-assist:latest"
}

variable "monthly_budget_gbp" {
  description = "STARTING monthly budget with alerts, not a hard ceiling. Raise it once we see the value we get."
  type        = number
  default     = 10
}

variable "budget_alert_thresholds" {
  description = "Percentages of the budget that send an alert email (actual spend)."
  type        = list(number)
  default     = [50, 80, 100]
}

variable "auto_stop_threshold_percent" {
  description = "Percentage of the budget (actual spend) at which the automatic switch-off stops the container app. Configurable; default 100%."
  type        = number
  default     = 100
  validation {
    condition     = var.auto_stop_threshold_percent >= 50 && var.auto_stop_threshold_percent <= 1000
    error_message = "auto_stop_threshold_percent must be between 50 and 1000."
  }
}

variable "alert_email" {
  description = "Where budget alerts go. Set this in a local terraform.tfvars file or the TF_VAR_alert_email environment variable. There is no default, so a real address is not committed."
  type        = string
}

variable "budget_start_date" {
  description = "First day of the budget period (RFC3339, first of a month)."
  type        = string
  default     = "2026-12-01T00:00:00Z"
}

variable "enable_openai" {
  description = "Manage the existing Foundry account and gpt-4.1-mini + embedding deployments. Import, do not recreate."
  type        = bool
  default     = true
}

variable "openai_chat_model_version" {
  description = "gpt-4.1-mini model version (Global Standard deployment)."
  type        = string
  default     = "2025-04-14"
}

variable "enable_event_hubs" {
  description = "Optional activity stream for demos. Off by default; switch on only while demoing, then off again."
  type        = bool
  default     = false
}

variable "event_hubs_sku" {
  description = "Event Hubs tier: Basic (cheapest, 1 consumer group) or Standard."
  type        = string
  default     = "Basic"
}

variable "per_ip_daily_limit" {
  description = "Per-IP daily request limit passed to the app."
  type        = number
  default     = 100
}

variable "global_daily_limit" {
  description = "Global daily request cap passed to the app (cost guard)."
  type        = number
  default     = 2000
}

variable "openai_chat_capacity" {
  description = "gpt-4.1-mini Global Standard capacity in thousands of tokens per minute. Portal is about 10-20."
  type        = number
  default     = 10
}

variable "openai_embedding_capacity" {
  description = "text-embedding-3-small Global Standard capacity in thousands of tokens per minute."
  type        = number
  default     = 10
}

variable "openai_embedding_model_version" {
  description = "text-embedding-3-small model version."
  type        = string
  default     = "1"
}

variable "enable_subscription_budget" {
  description = "Manage the existing subscription budget ukgolfmap-monthly. Import it before apply so Terraform does not try to create a second budget."
  type        = bool
  default     = true
}

variable "enable_claude_foundry" {
  description = "Create an optional Microsoft Foundry account in Sweden Central for Claude. Off by default. Do not apply until Damon has a paid PAYG subscription, has accepted the Claude Marketplace offer, and has said yes."
  type        = bool
  default     = false
}

variable "use_claude_chat" {
  description = "Point the Container App chat provider at AzureFoundryClaude. Off by default so applying enable_claude_foundry alone does not change the live chat model. Requires enable_claude_foundry."
  type        = bool
  default     = false
  validation {
    condition     = !var.use_claude_chat || var.enable_claude_foundry
    error_message = "use_claude_chat requires enable_claude_foundry to be true."
  }
}

variable "claude_foundry_location" {
  description = "Azure region for the Claude Foundry account. Europe Global Standard for Claude is Sweden Central only; UK South cannot host Claude."
  type        = string
  default     = "swedencentral"
}

variable "claude_resource_group_name" {
  description = "Resource group for the optional Sweden Central Foundry account. Separate from the UK South shared group."
  type        = string
  default     = "rg-shared-sweden-central"
}

variable "claude_foundry_account_name" {
  description = "Microsoft Foundry (AIServices) account name and custom subdomain in Sweden Central."
  type        = string
  default     = "aif-shared-swedencentral-damon"
}

variable "claude_foundry_project_name" {
  description = "Foundry project under the Sweden Central account."
  type        = string
  default     = "ukgolfmap-claude"
}

variable "claude_model_name" {
  description = "Claude deployment and model name (Foundry catalog id)."
  type        = string
  default     = "claude-haiku-5-5"
}

variable "claude_model_version" {
  description = "Foundry Claude model version. 1 is hosted on Anthropic infrastructure (the Europe Global Standard listing for Haiku 5.5)."
  type        = string
  default     = "1"
}

variable "claude_chat_capacity" {
  description = "Claude Global Standard capacity in thousands of tokens per minute."
  type        = number
  default     = 10
}

variable "daytime_warm" {
  type        = bool
  description = "When true, ca-golf-assist keeps one replica from 07:00 to 23:00 Europe/London and can scale to zero overnight. Off by default, so applying this stack unchanged leaves scale-to-zero in place. Does not change max_replicas (2)."
  default     = false
}
