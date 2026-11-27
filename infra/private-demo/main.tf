locals {
  tags = { project = "golf-assist", purpose = "private-demo", owner = "damon" }
  # GHCR is the default registry. ACR is created only when var.use_acr is true.
  registry_server = var.use_acr ? azurerm_container_registry.acr[0].login_server : var.registry_server
}

resource "azurerm_resource_group" "rg" {
  name     = var.resource_group_name
  location = var.location
  tags     = local.tags
}

resource "azurerm_log_analytics_workspace" "logs" {
  name                = "log-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  sku                 = "PerGB2018"
  retention_in_days   = 30
  daily_quota_gb      = 0.2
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

resource "azurerm_user_assigned_identity" "app" {
  name                = "id-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  tags                = local.tags
}

resource "azurerm_container_registry" "acr" {
  count               = var.use_acr ? 1 : 0
  name                = replace("acr${var.prefix}uksouth", "-", "")
  resource_group_name = azurerm_resource_group.rg.name
  location            = azurerm_resource_group.rg.location
  sku                 = "Basic"
  admin_enabled       = false
  tags                = local.tags
}

resource "azurerm_role_assignment" "app_acr" {
  count                = var.use_acr ? 1 : 0
  scope                = azurerm_container_registry.acr[0].id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}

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
    name  = "azure-openai-key"
    value = var.azure_openai_api_key
  }
  secret {
    name  = "admin-token"
    value = var.admin_token
  }
  secret {
    name  = "private-access-token"
    value = var.private_access_token
  }
  secret {
    name  = "registry-password"
    value = var.registry_password
  }

  dynamic "registry" {
    for_each = var.use_acr ? [1] : (var.registry_password != "" ? [1] : [])
    content {
      server               = local.registry_server
      username             = var.use_acr ? null : var.registry_username
      password_secret_name = var.use_acr ? null : "registry-password"
      identity             = var.use_acr ? azurerm_user_assigned_identity.app.id : null
    }
  }

  ingress {
    external_enabled = true
    target_port      = 8080
    transport        = "http"
    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
    dynamic "ip_security_restriction" {
      for_each = var.allowed_ip_cidrs
      content {
        name             = "allow-${ip_security_restriction.key}"
        action           = "Allow"
        ip_address_range = ip_security_restriction.value
        description      = "Allow-listed client"
      }
    }
  }

  template {
    min_replicas = 0
    max_replicas = 2

    http_scale_rule {
      name                = "http"
      concurrent_requests = "10"
    }

    container {
      name   = "api"
      image  = var.container_image
      cpu    = 0.25
      memory = "0.5Gi"

      liveness_probe {
        transport = "HTTP"
        path      = "/healthz"
        port      = 8080
      }
      readiness_probe {
        transport = "HTTP"
        path      = "/healthz"
        port      = 8080
      }

      env {
        name  = "AZURE_CLIENT_ID"
        value = azurerm_user_assigned_identity.app.client_id
      }
      env {
        name  = "APPLICATIONINSIGHTS_CONNECTION_STRING"
        value = azurerm_application_insights.ai.connection_string
      }
      env {
        name        = "AZURE_OPENAI_API_KEY"
        secret_name = "azure-openai-key"
      }
      env {
        name  = "GolfAssist__AllowAzure"
        value = "true"
      }
      env {
        name  = "GolfAssist__Ai__AzureLive"
        value = "true"
      }
      env {
        name  = "GolfAssist__Ai__AzureOpenAIEndpoint"
        value = var.azure_openai_endpoint
      }
      env {
        name  = "GolfAssist__Ai__AzureApiStyle"
        value = "OpenAIV1"
      }
      env {
        name  = "GolfAssist__Ai__AzureChatDeployment"
        value = "gpt-4.1-mini"
      }
      env {
        name  = "GolfAssist__Ai__AzureEmbeddingDeployment"
        value = "text-embedding-3-small"
      }
      env {
        name  = "GolfAssist__Ai__ChatProvider"
        value = "AzureOpenAI"
      }
      env {
        name  = "GolfAssist__Ai__EmbeddingProvider"
        value = "AzureOpenAI"
      }
      env {
        name  = "GolfAssist__DataPath"
        value = var.data_path
      }
      env {
        name  = "GolfAssist__ListingBaseUrl"
        value = var.listing_base_url
      }
      env {
        name  = "GolfAssist__Ai__PriceGbpPer1MInput"
        value = "0.3007"
      }
      env {
        name  = "GolfAssist__Ai__PriceGbpPer1MOutput"
        value = "1.2030"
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
        name        = "GolfAssist__Admin__Token"
        secret_name = "admin-token"
      }
      env {
        name        = "GolfAssist__Private__Token"
        secret_name = "private-access-token"
      }
      env {
        name  = "GolfAssist__Ops__RequireLogin"
        value = "true"
      }
      # Public read-only showcase: GET /dashboard, /ops/dashboard and their four aggregate JSON endpoints open without a
      # login (own per-minute rate limit, noindex). /admin, /api/ask, /mcp and /hooks keep their tokens.
      env {
        name  = "GolfAssist__Ops__PublicReadOnly"
        value = tostring(var.ops_public_read_only)
      }
      # /dashboard reads the in-memory activity ring. Counts, latencies and ratings only: no question text is kept.
      env {
        name  = "GolfAssist__Events__Enabled"
        value = tostring(var.activity_events_enabled)
      }
      env {
        name  = "GolfAssist__Events__StoreText"
        value = "false"
      }
    }
  }
}
