locals {
  tags = { project = "golf-assist", phase = "1", owner = "damon" }
  queues = {
    reindex       = "course-reindex"
    report_change = "report-change"
  }
}

data "azurerm_client_config" "current" {}

resource "azurerm_resource_group" "rg" {
  name     = "rg-${var.prefix}"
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

# ---------- Azure OpenAI: gpt-4.1-mini, UK South regional (Damon's choice) ----------
resource "azurerm_cognitive_account" "openai" {
  count                 = var.enable_openai ? 1 : 0
  name                  = "oai-${var.prefix}"
  location              = azurerm_resource_group.rg.location
  resource_group_name   = azurerm_resource_group.rg.name
  kind                  = "OpenAI"
  sku_name              = "S0"
  custom_subdomain_name = "oai-${var.prefix}"
  local_auth_enabled    = false
  tags                  = local.tags
}

resource "azurerm_cognitive_deployment" "chat" {
  count                = var.enable_openai ? 1 : 0
  name                 = "gpt-4.1-mini"
  cognitive_account_id = azurerm_cognitive_account.openai[0].id
  model {
    format  = "OpenAI"
    name    = "gpt-4.1-mini"
    version = var.openai_chat_model_version
  }
  sku {
    name     = "Standard" # regional (UK South), not Global
    capacity = 10         # thousand tokens per minute: a low cap is a cost guard
  }
}

resource "azurerm_cognitive_deployment" "embed" {
  count                = var.enable_openai ? 1 : 0
  name                 = "text-embedding-3-small"
  cognitive_account_id = azurerm_cognitive_account.openai[0].id
  model {
    format  = "OpenAI"
    name    = "text-embedding-3-small"
    version = "1"
  }
  sku {
    name     = "Standard"
    capacity = 10
  }
}

resource "azurerm_role_assignment" "app_openai" {
  count                = var.enable_openai ? 1 : 0
  scope                = azurerm_cognitive_account.openai[0].id
  role_definition_name = "Cognitive Services OpenAI User"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}
