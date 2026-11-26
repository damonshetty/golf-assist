locals {
  tags = { project = "golf-assist", phase = "1", owner = "damon" }
  queues = {
    reindex       = "course-reindex"
    report_change = "report-change"
  }
}

data "azurerm_client_config" "current" {}

# Existing shared group (import before any apply). Holds the Foundry account and model deployments.
resource "azurerm_resource_group" "shared" {
  name     = var.shared_resource_group_name
  location = var.location
  tags     = local.tags
}

# Site-specific group for Container Apps, Search, Service Bus, etc. Not created yet. Do not apply until Damon says yes.
resource "azurerm_resource_group" "rg" {
  name     = var.site_resource_group_name
  location = var.location
  tags     = local.tags
}

# ---------- Observability ----------
resource "azurerm_log_analytics_workspace" "logs" {
  name                = "log-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  sku                 = "PerGB2018"
  retention_in_days   = 30
  daily_quota_gb      = 0.2 # stays inside the 5 GB/month free allowance
  tags                = local.tags
}

resource "azurerm_application_insights" "ai" {
  name                = "appi-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  workspace_id        = azurerm_log_analytics_workspace.logs.id
  application_type    = "web"
  sampling_percentage = 50
  tags                = local.tags
}

# ---------- Secrets (keyless where possible; Key Vault holds the webhook and admin secrets) ----------
resource "azurerm_key_vault" "kv" {
  name                       = "kv-${var.prefix}"
  location                   = azurerm_resource_group.rg.location
  resource_group_name        = azurerm_resource_group.rg.name
  tenant_id                  = data.azurerm_client_config.current.tenant_id
  sku_name                   = "standard"
  rbac_authorization_enabled = true
  purge_protection_enabled   = false
  soft_delete_retention_days = 7
  tags                       = local.tags
}

resource "azurerm_user_assigned_identity" "app" {
  name                = "id-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  tags                = local.tags
}

resource "azurerm_role_assignment" "app_kv" {
  scope                = azurerm_key_vault.kv.id
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}

# ---------- Retrieval: Azure AI Search Free (1 per subscription, 50 MB) ----------
resource "azurerm_search_service" "search" {
  name                          = "srch-${var.prefix}"
  location                      = azurerm_resource_group.rg.location
  resource_group_name           = azurerm_resource_group.rg.name
  sku                           = "free"
  local_authentication_enabled  = false
  public_network_access_enabled = true
  tags                          = local.tags
}

resource "azurerm_role_assignment" "app_search" {
  scope                = azurerm_search_service.search.id
  role_definition_name = "Search Index Data Contributor"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}

# ---------- Microsoft Foundry (AIServices) in the shared resource group ----------
# Matches the account Damon created: aif-shared-uksouth-damon, project ukgolfmap,
# Global Standard deployments (UK South regional quota was insufficient; Data Zone was unsupported).
# Import these before any apply. See infra/IMPORT.md.
resource "azurerm_cognitive_account" "foundry" {
  count                      = var.enable_openai ? 1 : 0
  name                       = var.foundry_account_name
  location                   = azurerm_resource_group.shared.location
  resource_group_name        = azurerm_resource_group.shared.name
  kind                       = "AIServices"
  sku_name                   = "S0"
  custom_subdomain_name      = var.foundry_account_name
  project_management_enabled = true
  # API key auth is on because the local/box path uses AZURE_OPENAI_API_KEY. Managed identity is the later goal.
  local_auth_enabled = true
  tags               = local.tags
  identity {
    type = "SystemAssigned"
  }
}

resource "azurerm_cognitive_account_project" "ukgolfmap" {
  count                = var.enable_openai ? 1 : 0
  name                 = var.foundry_project_name
  cognitive_account_id = azurerm_cognitive_account.foundry[0].id
  location             = azurerm_resource_group.shared.location
  identity {
    type = "SystemAssigned"
  }
}

resource "azurerm_cognitive_deployment" "chat" {
  count                = var.enable_openai ? 1 : 0
  name                 = "gpt-4.1-mini"
  cognitive_account_id = azurerm_cognitive_account.foundry[0].id
  rai_policy_name      = var.foundry_rai_policy_name
  model {
    format  = "OpenAI"
    name    = "gpt-4.1-mini"
    version = var.openai_chat_model_version
  }
  sku {
    name     = "GlobalStandard"
    capacity = var.openai_chat_capacity
  }
}

resource "azurerm_cognitive_deployment" "embed" {
  count                = var.enable_openai ? 1 : 0
  name                 = "text-embedding-3-small"
  cognitive_account_id = azurerm_cognitive_account.foundry[0].id
  rai_policy_name      = var.foundry_rai_policy_name
  model {
    format  = "OpenAI"
    name    = "text-embedding-3-small"
    version = var.openai_embedding_model_version
  }
  sku {
    name     = "GlobalStandard"
    capacity = var.openai_embedding_capacity
  }
}

resource "azurerm_role_assignment" "app_openai" {
  count                = var.enable_openai ? 1 : 0
  scope                = azurerm_cognitive_account.foundry[0].id
  role_definition_name = "Cognitive Services OpenAI User"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}
