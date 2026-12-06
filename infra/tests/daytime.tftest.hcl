# Plans the module with a fake Azure provider. No login, no secrets, no apply.
# The addresses and ids below are placeholders for the mock, not real accounts.

mock_provider "azurerm" {
  mock_data "azurerm_client_config" {
    defaults = {
      tenant_id = "00000000-0000-0000-0000-000000000000"
      object_id = "00000000-0000-0000-0000-000000000000"
    }
  }
}

variables {
  # The budget resource expects a resource id, not a bare UUID.
  subscription_id = "/subscriptions/00000000-0000-0000-0000-000000000000"
  alert_email     = "you@example.com"
}

run "default_off_matches_current_scale" {
  command = plan

  assert {
    condition     = azurerm_container_app.api.template[0].min_replicas == 0
    error_message = "The default minimum must stay 0 so the app can scale to zero."
  }

  assert {
    condition     = azurerm_container_app.api.template[0].max_replicas == 2
    error_message = "max_replicas must stay 2."
  }

  assert {
    condition     = length(azurerm_container_app.api.template[0].custom_scale_rule) == 0
    error_message = "With daytime_warm off, no cron scale rule should be rendered (same as the current live config)."
  }

  assert {
    condition     = length(azurerm_container_app.api.template[0].http_scale_rule) == 0
    error_message = "With daytime_warm off, no explicit HTTP scale rule should be rendered, so Azure keeps its implicit HTTP rule."
  }
}

run "daytime_cron_and_http" {
  command = plan

  variables {
    daytime_warm = true
  }

  assert {
    condition     = azurerm_container_app.api.template[0].min_replicas == 0
    error_message = "Daytime mode keeps the minimum at 0 so overnight can scale to zero."
  }

  assert {
    condition     = azurerm_container_app.api.template[0].max_replicas == 2
    error_message = "max_replicas must stay 2 when daytime_warm is on."
  }

  assert {
    condition     = one(azurerm_container_app.api.template[0].custom_scale_rule).custom_rule_type == "cron"
    error_message = "ca-golf-assist should have one cron scale rule."
  }

  assert {
    condition     = one(azurerm_container_app.api.template[0].custom_scale_rule).metadata["timezone"] == "Europe/London"
    error_message = "The cron rule should use UK time so BST and GMT are handled."
  }

  assert {
    condition     = one(azurerm_container_app.api.template[0].custom_scale_rule).metadata["start"] == "0 7 * * *"
    error_message = "The daytime rule should start at 07:00."
  }

  assert {
    condition     = one(azurerm_container_app.api.template[0].custom_scale_rule).metadata["end"] == "0 23 * * *"
    error_message = "The daytime rule should end at 23:00."
  }

  assert {
    condition     = one(azurerm_container_app.api.template[0].custom_scale_rule).metadata["desiredReplicas"] == "1"
    error_message = "The daytime rule should ask for one replica."
  }

  assert {
    condition     = one(azurerm_container_app.api.template[0].http_scale_rule).concurrent_requests == "10"
    error_message = "The HTTP rule should stay at Azure's default of 10 so a night-time request can still wake one replica."
  }
}
