# Optional Microsoft Foundry account in Sweden Central for Claude models.
# Off by default. Do not plan or apply against Azure until Damon has:
#   1. Converted the Free Trial subscription to paid pay-as-you-go
#   2. Accepted the Claude Platform on Foundry Marketplace offer himself
#   3. Said yes to creating these resources
# This does not switch the live Container App's chat model. Set use_claude_chat
# only after the account exists and a comparison eval has been reviewed.

resource "azurerm_resource_group" "claude" {
  count    = var.enable_claude_foundry ? 1 : 0
  name     = var.claude_resource_group_name
  location = var.claude_foundry_location
  tags     = merge(local.tags, { purpose = "claude-foundry" })
}

resource "azurerm_cognitive_account" "claude" {
  count                      = var.enable_claude_foundry ? 1 : 0
  name                       = var.claude_foundry_account_name
  location                   = azurerm_resource_group.claude[0].location
  resource_group_name        = azurerm_resource_group.claude[0].name
  kind                       = "AIServices"
  sku_name                   = "S0"
  custom_subdomain_name      = var.claude_foundry_account_name
  project_management_enabled = true
  # API key auth for the local/box path (AZURE_FOUNDRY_CLAUDE_API_KEY). Managed identity is the later goal.
  local_auth_enabled = true
  tags               = merge(local.tags, { purpose = "claude-foundry" })
  identity {
    type = "SystemAssigned"
  }
}

resource "azurerm_cognitive_account_project" "claude" {
  count                = var.enable_claude_foundry ? 1 : 0
  name                 = var.claude_foundry_project_name
  cognitive_account_id = azurerm_cognitive_account.claude[0].id
  location             = azurerm_resource_group.claude[0].location
  identity {
    type = "SystemAssigned"
  }
}

# Marketplace terms must already have been accepted or this deployment will fail on apply.
# Version 1 is Anthropic-hosted (the Global Standard option listed for Europe / Sweden Central).
resource "azurerm_cognitive_deployment" "claude_chat" {
  count                = var.enable_claude_foundry ? 1 : 0
  name                 = var.claude_model_name
  cognitive_account_id = azurerm_cognitive_account.claude[0].id
  model {
    format  = "Anthropic"
    name    = var.claude_model_name
    version = var.claude_model_version
  }
  sku {
    name     = "GlobalStandard"
    capacity = var.claude_chat_capacity
  }
}

resource "azurerm_role_assignment" "app_claude" {
  count                = var.enable_claude_foundry ? 1 : 0
  scope                = azurerm_cognitive_account.claude[0].id
  role_definition_name = "Cognitive Services User"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}
