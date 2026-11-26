# ---------- Budget: a STARTING budget with alerts (not a hard ceiling) + a configurable automatic switch-off ----------
# Azure budgets only notify; they never stop spending by themselves. The switch-off is ours: when actual spend reaches
# var.auto_stop_threshold_percent of the budget, the action group calls an Automation runbook that stops the
# container app (POST .../containerApps/{name}/stop). Damon can raise the budget or the threshold at any time.

resource "azurerm_monitor_action_group" "budget_email" {
  name                = "ag-${var.prefix}-budget"
  resource_group_name = azurerm_resource_group.rg.name
  short_name          = "budget"
  email_receiver {
    name          = "owner"
    email_address = var.alert_email
  }
}

resource "azurerm_automation_account" "ops" {
  name                = "aa-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  sku_name            = "Basic"
  identity {
    type = "SystemAssigned"
  }
  tags = local.tags
}

resource "azurerm_role_assignment" "ops_stop_app" {
  scope                = azurerm_container_app.api.id
  role_definition_name = "Contributor"
  principal_id         = azurerm_automation_account.ops.identity[0].principal_id
}

resource "azurerm_automation_runbook" "stop_app" {
  name                    = "Stop-GolfAssist"
  location                = azurerm_resource_group.rg.location
  resource_group_name     = azurerm_resource_group.rg.name
  automation_account_name = azurerm_automation_account.ops.name
  runbook_type            = "PowerShell72"
  log_progress            = true
  log_verbose             = false
  description             = "Budget switch-off: stops the Golf Assist container app."
  content                 = <<-PS
    param([object]$WebhookData)
    Connect-AzAccount -Identity | Out-Null
    $path = "${azurerm_container_app.api.id}/stop?api-version=2024-03-01"
    Invoke-AzRestMethod -Method POST -Path $path | Out-Null
    Write-Output "Golf Assist container app stopped by the budget switch-off."
  PS
}

resource "azurerm_automation_webhook" "stop_app" {
  name                    = "budget-stop"
  resource_group_name     = azurerm_resource_group.rg.name
  automation_account_name = azurerm_automation_account.ops.name
  expiry_time             = "2027-12-31T00:00:00Z"
  enabled                 = true
  runbook_name            = azurerm_automation_runbook.stop_app.name
}

resource "azurerm_monitor_action_group" "budget_stop" {
  name                = "ag-${var.prefix}-stop"
  resource_group_name = azurerm_resource_group.rg.name
  short_name          = "autostop"
  email_receiver {
    name          = "owner"
    email_address = var.alert_email
  }
  webhook_receiver {
    name                    = "stop-runbook"
    service_uri             = azurerm_automation_webhook.stop_app.uri
    use_common_alert_schema = true
  }
}

resource "azurerm_consumption_budget_resource_group" "budget" {
  name              = "budget-${var.prefix}"
  resource_group_id = azurerm_resource_group.rg.id
  amount            = var.monthly_budget_gbp # in the billing currency (GBP for a UK account)
  time_grain        = "Monthly"

  time_period {
    start_date = var.budget_start_date
  }

  dynamic "notification" {
    for_each = toset(var.budget_alert_thresholds)
    content {
      enabled        = true
      threshold      = notification.value
      operator       = "GreaterThanOrEqualTo"
      threshold_type = "Actual"
      contact_groups = [azurerm_monitor_action_group.budget_email.id]
    }
  }

  notification {
    enabled        = true
    threshold      = 100
    operator       = "GreaterThanOrEqualTo"
    threshold_type = "Forecasted"
    contact_groups = [azurerm_monitor_action_group.budget_email.id]
  }

  notification {
    enabled        = true
    threshold      = var.auto_stop_threshold_percent
    operator       = "GreaterThanOrEqualTo"
    threshold_type = "Actual"
    contact_groups = [azurerm_monitor_action_group.budget_stop.id]
  }
}

# Subscription budget Damon already created in the portal (£10, alerts at 50/80/100% to the alert email).
# Import it before any apply (see IMPORT.md). This resource models the email alerts only.
# Auto-stop stays on the site resource-group budget above so a Terraform apply cannot change the live
# subscription budget's action groups without an explicit later decision.
resource "azurerm_consumption_budget_subscription" "monthly" {
  count           = var.enable_subscription_budget ? 1 : 0
  name            = var.subscription_budget_name
  subscription_id = var.subscription_id
  amount          = var.monthly_budget_gbp
  time_grain      = "Monthly"

  time_period {
    start_date = var.budget_start_date
  }

  dynamic "notification" {
    for_each = toset(var.budget_alert_thresholds)
    content {
      enabled        = true
      threshold      = notification.value
      operator       = "GreaterThanOrEqualTo"
      threshold_type = "Actual"
      contact_emails = [var.alert_email]
    }
  }
}
