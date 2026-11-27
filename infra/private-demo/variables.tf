variable "subscription_id" {
  description = "Azure subscription id. Not a secret, but do not commit a real value."
  type        = string
  default     = "00000000-0000-0000-0000-000000000000"
}

variable "location" {
  description = "Azure region for the Container Apps environment and the site resource group."
  type        = string
  default     = "uksouth"
}

variable "resource_group_name" {
  description = "Site resource group for the Container Apps environment and app. Defaults to the existing empty rg-ukgolfmap-uk-south. Import this group before apply. Do not put the app in rg-shared-uk-south (Foundry stays there)."
  type        = string
  default     = "rg-ukgolfmap-uk-south"
}

variable "prefix" {
  description = "Name prefix. With the default, the app is ca-golf-assist and the environment is cae-golf-assist."
  type        = string
  default     = "golf-assist"
}

variable "container_image" {
  description = "Image to run, including tag. Build and push this before apply."
  type        = string
  default     = "ghcr.io/damonshetty/golf-assist:latest"
}

variable "registry_server" {
  description = "Registry host. ghcr.io (recommended, currently no image storage charge) or an ACR login server."
  type        = string
  default     = "ghcr.io"
}

variable "registry_username" {
  description = "Registry username. For GHCR, the GitHub user. Leave empty when using ACR + managed identity."
  type        = string
  default     = "damonshetty"
  sensitive   = true
}

variable "registry_password" {
  description = "GHCR PAT (read:packages) or ACR password. Put this only in a gitignored tfvars file."
  type        = string
  default     = ""
  sensitive   = true
}

variable "use_acr" {
  description = "If true, create an Azure Container Registry Basic in this resource group. Adds a monthly base charge. Default false (use GHCR)."
  type        = bool
  default     = false
}

variable "azure_openai_endpoint" {
  type    = string
  default = "https://aif-shared-uksouth-damon.services.ai.azure.com/"
}

variable "azure_openai_api_key" {
  description = "Foundry API key, injected as a Container Apps secret. Never commit a real value."
  type        = string
  default     = ""
  sensitive   = true
}

variable "admin_token" {
  description = "Token for /ops and /dashboard."
  type        = string
  default     = ""
  sensitive   = true
}

variable "private_access_token" {
  description = "Token required on /api, /mcp and /hooks (header X-GolfAssist-Token). This is what makes the public FQDN private enough for a demo."
  type        = string
  default     = ""
  sensitive   = true
}

variable "allowed_ip_cidrs" {
  description = "Optional ingress allow-list (CIDR). Empty means no IP filter; the private access token still applies."
  type        = list(string)
  default     = []
}

variable "data_path" {
  description = "Courses file inside the image. The published image bakes in the public 92-course snapshot."
  type        = string
  default     = "/app/data/launch92/courses.json"
}

variable "listing_base_url" {
  description = "Origin used for course listing_url values (paths stay /places/...)."
  type        = string
  default     = "https://ukgolfmap.co.uk"
}

variable "per_ip_daily_limit" {
  type    = number
  default = 100
}

variable "global_daily_limit" {
  type    = number
  default = 2000
}

variable "ops_public_read_only" {
  description = "Open the read-only showcase (GET /dashboard, /ops/dashboard, /api/activity/aggregates, /ops/slo, /ops/alerts, /ops/flags) without a login. Aggregates only; /admin and the visitor API keep their tokens."
  type        = bool
  default     = false
}

variable "activity_events_enabled" {
  description = "Keep the in-memory activity ring that /dashboard reads (counts, latencies, ratings; question text is not stored)."
  type        = bool
  default     = false
}
