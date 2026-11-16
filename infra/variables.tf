variable "subscription_id" {
  description = "Azure subscription id (Phase 1). Not a secret, but never committed with a real value."
  type        = string
  default     = "00000000-0000-0000-0000-000000000000"
}

variable "location" {
  description = "Azure region. UK South keeps data and the gpt-4.1-mini regional deployment in the UK."
  type        = string
  default     = "uksouth"
}

variable "prefix" {
  description = "Short name prefix for resources."
  type        = string
  default     = "golfassist"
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
  description = "Where budget alerts go (Damon's choice; placeholder until he confirms)."
  type        = string
  default     = "alerts@example.invalid"
}

variable "budget_start_date" {
  description = "First day of the budget period (RFC3339, first of a month)."
  type        = string
  default     = "2026-12-01T00:00:00Z"
}

variable "enable_openai" {
  description = "Create the Azure OpenAI account and gpt-4.1-mini (UK South regional) + embedding deployments."
  type        = bool
  default     = true
}

variable "openai_chat_model_version" {
  description = "gpt-4.1-mini model version to deploy (check the regional model list in Phase 1)."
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
