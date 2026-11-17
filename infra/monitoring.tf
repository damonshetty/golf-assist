# ---------- SLO alerts (Azure Monitor, Phase 1). VALIDATE ONLY: never applied in Phase 0. ----------
# Same rules as the local evaluator (src/GolfAssist.Api/Ops.cs) and docs/ops/slo.md, over the App Insights tables the
# Azure Monitor OpenTelemetry exporter writes: requests (server spans), dependencies, traces (logs), customMetrics
# (the GolfAssist meter). Metric names are stable; see src/GolfAssist.Core/Observability/Telemetry.cs.

resource "azurerm_monitor_action_group" "ops" {
  name                = "ag-${var.prefix}-ops"
  resource_group_name = azurerm_resource_group.rg.name
  short_name          = "golfops"
  email_receiver {
    name          = "owner"
    email_address = var.alert_email
  }
  tags = local.tags
}

locals {
  slo_alerts = {
    invented_fee_served = {
      severity    = 1
      window      = "PT5M"
      frequency   = "PT5M"
      description = "An answer reached a client with a GBP figure that is not a hand re-checked fee of a cited record (SLO: 0). Runbook: docs/ops/runbook.md#invented-fee-served"
      query       = <<-KQL
        customMetrics
        | where name == "golfassist.invented_fees.served"
        | summarize served = sum(valueSum)
        | where served > 0
      KQL
    }
    # Multi-window burn rate for the 99.5% availability SLO (30-day budget = 0.5%): page at 14.4x over 1 h
    # (2% of the monthly budget in an hour) and ticket at 6x over 6 h. 429s and kill-switch 503s are excluded.
    availability_fast_burn = {
      severity    = 2
      window      = "PT1H"
      frequency   = "PT5M"
      description = "Availability error budget burning at >14.4x over 1 h. Runbook: docs/ops/runbook.md#availability-burn"
      query       = <<-KQL
        requests
        | where url has "/api/" or url has "/mcp"
        | where resultCode != "429" and resultCode != "503"
        | summarize total = count(), bad = countif(toint(resultCode) >= 500)
        | where total >= 20 and todouble(bad) / total > 14.4 * 0.005
      KQL
    }
    availability_slow_burn = {
      severity    = 3
      window      = "PT6H"
      frequency   = "PT30M"
      description = "Availability error budget burning at >6x over 6 h. Runbook: docs/ops/runbook.md#availability-burn"
      query       = <<-KQL
        requests
        | where url has "/api/" or url has "/mcp"
        | where resultCode != "429" and resultCode != "503"
        | summarize total = count(), bad = countif(toint(resultCode) >= 500)
        | where total >= 50 and todouble(bad) / total > 6 * 0.005
      KQL
    }
    model_unavailable = {
      severity    = 3
      window      = "PT5M"
      frequency   = "PT5M"
      description = "More than 20% of llm asks were served as llm-unavailable (model down, slow or circuit open). Runbook: docs/ops/runbook.md#model-unavailable"
      query       = <<-KQL
        customMetrics
        | where name == "golfassist.answers"
        | extend mode = tostring(customDimensions["mode"])
        | where mode in ("llm", "llm-fallback", "llm-unavailable")
        | summarize llm = sum(valueSum), unavailable = sumif(valueSum, mode == "llm-unavailable")
        | where llm >= 3 and unavailable / llm > 0.2
      KQL
    }
    ask_latency_p95 = {
      severity    = 3
      window      = "PT5M"
      frequency   = "PT5M"
      description = "Per-mode /api/ask p95 above the objective: llm asks (Azure target 4 s) or grounded asks (2 s). Per mode, because fast grounded asks hid slow llm asks in drill 2. Runbook: docs/ops/runbook.md#ask-latency"
      query       = <<-KQL
        dependencies
        | where name == "answer.ask"
        | extend mode = tostring(customDimensions["golfassist.mode"])
        | extend kind = iff(mode startswith "llm", "llm", "grounded")
        | summarize n = count(), p95 = percentile(duration, 95) by kind
        | where (kind == "llm" and n >= 3 and p95 > 4000) or (kind == "grounded" and n >= 5 and p95 > 2000)
      KQL
    }
    guard_fallback_spike = {
      severity    = 4
      window      = "PT1H"
      frequency   = "PT15M"
      description = "More than 40% of llm asks fell back on the groundedness guard over 1 h (ticket, not page). Runbook: docs/ops/runbook.md#guard-fallback-spike"
      query       = <<-KQL
        customMetrics
        | where name == "golfassist.answers"
        | extend mode = tostring(customDimensions["mode"])
        | where mode in ("llm", "llm-fallback", "llm-unavailable")
        | summarize llm = sum(valueSum), fell_back = sumif(valueSum, mode == "llm-fallback")
        | where llm >= 20 and fell_back / llm > 0.4
      KQL
    }
  }
}

resource "azurerm_monitor_scheduled_query_rules_alert_v2" "slo" {
  for_each             = local.slo_alerts
  name                 = "alert-${var.prefix}-${replace(each.key, "_", "-")}"
  resource_group_name  = azurerm_resource_group.rg.name
  location             = azurerm_resource_group.rg.location
  scopes               = [azurerm_application_insights.ai.id]
  description          = each.value.description
  severity             = each.value.severity
  window_duration      = each.value.window
  evaluation_frequency = each.value.frequency
  criteria {
    query                   = each.value.query
    time_aggregation_method = "Count"
    operator                = "GreaterThan"
    threshold               = 0
    failing_periods {
      minimum_failing_periods_to_trigger_alert = 1
      number_of_evaluation_periods             = 1
    }
  }
  action {
    action_groups = [azurerm_monitor_action_group.ops.id]
  }
  auto_mitigation_enabled = true
  tags                    = local.tags
}

# SLO workbook (dashboard) from the committed JSON definition.
resource "azurerm_application_insights_workbook" "slo" {
  name                = "6f1b4f2e-8a43-4c4b-9a55-2f8d4b6c0a11" # workbooks need a GUID name
  resource_group_name = azurerm_resource_group.rg.name
  location            = azurerm_resource_group.rg.location
  display_name        = "Golf Assist - SLOs and answer quality"
  source_id           = lower(azurerm_application_insights.ai.id)
  data_json           = file("${path.module}/../ops/dashboards/azure-workbook.json")
  tags                = local.tags
}
