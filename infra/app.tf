# ---------- Container Apps (Consumption, scale to zero) ----------
resource "azurerm_container_app_environment" "env" {
  name                       = "cae-${var.prefix}"
  location                   = azurerm_resource_group.rg.location
  resource_group_name        = azurerm_resource_group.rg.name
  log_analytics_workspace_id = azurerm_log_analytics_workspace.logs.id
  tags                       = local.tags
}

resource "azurerm_container_app" "api" {
  name                         = "ca-${var.prefix}"
  container_app_environment_id = azurerm_container_app_environment.env.id
  resource_group_name          = azurerm_resource_group.rg.name
  revision_mode                = "Single"
  tags                         = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.app.id]
  }

  secret {
    name                = "hooks-secret"
    key_vault_secret_id = "${azurerm_key_vault.kv.vault_uri}secrets/hooks-secret"
    identity            = azurerm_user_assigned_identity.app.id
  }
  secret {
    name                = "admin-token"
    key_vault_secret_id = "${azurerm_key_vault.kv.vault_uri}secrets/admin-token"
    identity            = azurerm_user_assigned_identity.app.id
  }

  ingress {
    external_enabled = true
    target_port      = 8080
    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = 0
    max_replicas = 2

    # Defining a cron rule replaces the platform's implicit HTTP rule, so the
    # HTTP rule is repeated here. Ten concurrent requests is Azure's default.
    # The replica count is the higher of the rules, then clamped to min and max.
    # Outside 07:00-23:00 London the cron rule asks for 0 and HTTP can still wake one replica.
    dynamic "custom_scale_rule" {
      for_each = var.daytime_warm ? [1] : []
      content {
        name             = "daytime"
        custom_rule_type = "cron"
        metadata = {
          timezone        = "Europe/London"
          start           = "0 7 * * *"
          end             = "0 23 * * *"
          desiredReplicas = "1"
        }
      }
    }

    dynamic "http_scale_rule" {
      for_each = var.daytime_warm ? [1] : []
      content {
        name                = "http"
        concurrent_requests = "10"
      }
    }

    container {
      name   = "api"
      image  = var.container_image
      cpu    = 0.25
      memory = "0.5Gi"

      env {
        name  = "AZURE_CLIENT_ID"
        value = azurerm_user_assigned_identity.app.client_id
      }
      env {
        name  = "APPLICATIONINSIGHTS_CONNECTION_STRING"
        value = azurerm_application_insights.ai.connection_string
      }
      env {
        name  = "GolfAssist__Telemetry__Exporter"
        value = "azuremonitor"
      }
      env {
        name  = "GolfAssist__Telemetry__SampleRatio"
        value = "0.5"
      }
      env {
        name  = "GolfAssist__AllowAzure"
        value = "true"
      }
      env {
        name  = "GolfAssist__RateLimit__PerIpPerDay"
        value = tostring(var.per_ip_daily_limit)
      }
      env {
        name  = "GolfAssist__RateLimit__GlobalPerDay"
        value = tostring(var.global_daily_limit)
      }
      env {
        name  = "GolfAssist__Ai__ChatProvider"
        value = var.use_claude_chat ? "AzureFoundryClaude" : (var.enable_openai ? "AzureOpenAI" : "None")
      }
      env {
        name  = "GolfAssist__Ai__AzureOpenAIEndpoint"
        value = var.enable_openai ? "https://${azurerm_cognitive_account.foundry[0].custom_subdomain_name}.services.ai.azure.com/" : ""
      }
      env {
        name  = "GolfAssist__Ai__AzureApiStyle"
        value = "OpenAIV1"
      }
      env {
        name  = "GolfAssist__Ai__EmbeddingProvider"
        value = var.enable_openai ? "AzureOpenAI" : "Local"
      }
      env {
        name  = "GolfAssist__Ai__AzureChatDeployment"
        value = "gpt-4.1-mini"
      }
      env {
        name  = "GolfAssist__Ai__AzureEmbeddingDeployment"
        value = "text-embedding-3-small"
      }
      dynamic "env" {
        for_each = var.enable_claude_foundry ? [1] : []
        content {
          name  = "GolfAssist__Ai__AzureClaudeEndpoint"
          value = "https://${azurerm_cognitive_account.claude[0].custom_subdomain_name}.services.ai.azure.com/anthropic"
        }
      }
      dynamic "env" {
        for_each = var.enable_claude_foundry ? [1] : []
        content {
          name  = "GolfAssist__Ai__AzureClaudeDeployment"
          value = var.claude_model_name
        }
      }
      env {
        name  = "GolfAssist__Ai__VectorStore"
        value = "AzureAISearch"
      }
      env {
        name  = "GolfAssist__Ai__AzureSearchEndpoint"
        value = "https://${azurerm_search_service.search.name}.search.windows.net"
      }
      env {
        name  = "GolfAssist__Messaging__Provider"
        value = "AzureServiceBus"
      }
      env {
        name  = "GolfAssist__Messaging__ServiceBusNamespace"
        value = "${azurerm_servicebus_namespace.sb.name}.servicebus.windows.net"
      }
      env {
        name  = "GolfAssist__Events__Enabled"
        value = var.enable_event_hubs ? "true" : "false"
      }
      env {
        name  = "GolfAssist__Events__Provider"
        value = "AzureEventHubs"
      }
      env {
        name  = "GolfAssist__Events__EventHubsNamespace"
        value = var.enable_event_hubs ? "${azurerm_eventhub_namespace.eh[0].name}.servicebus.windows.net" : ""
      }
      env {
        name        = "GolfAssist__Hooks__Secret"
        secret_name = "hooks-secret"
      }
      env {
        name        = "GolfAssist__Admin__Token"
        secret_name = "admin-token"
      }
    }
  }
}
