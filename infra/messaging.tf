# ---------- Service Bus Basic: re-index and report-change queues, each with its built-in dead-letter queue ----------
resource "azurerm_servicebus_namespace" "sb" {
  name                = "sb-${var.prefix}"
  location            = azurerm_resource_group.rg.location
  resource_group_name = azurerm_resource_group.rg.name
  sku                 = "Basic"
  local_auth_enabled  = false
  tags                = local.tags
}

resource "azurerm_servicebus_queue" "q" {
  for_each                             = local.queues
  name                                 = each.value
  namespace_id                         = azurerm_servicebus_namespace.sb.id
  max_delivery_count                   = 5    # then the message moves to <queue>/$DeadLetterQueue
  dead_lettering_on_message_expiration = true # expired messages also go to the DLQ
  default_message_ttl                  = "P7D"
  lock_duration                        = "PT1M"
  max_size_in_megabytes                = 1024
}

resource "azurerm_role_assignment" "app_sb" {
  scope                = azurerm_servicebus_namespace.sb.id
  role_definition_name = "Azure Service Bus Data Owner" # send, receive and dead-letter replay
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}

# ---------- Optional Event Hubs: anonymised activity stream, demos only ----------
resource "azurerm_eventhub_namespace" "eh" {
  count                        = var.enable_event_hubs ? 1 : 0
  name                         = "evh-${var.prefix}"
  location                     = azurerm_resource_group.rg.location
  resource_group_name          = azurerm_resource_group.rg.name
  sku                          = var.event_hubs_sku
  capacity                     = 1
  local_authentication_enabled = false
  tags                         = local.tags
}

resource "azurerm_eventhub" "activity" {
  count             = var.enable_event_hubs ? 1 : 0
  name              = "assistant-activity"
  namespace_id      = azurerm_eventhub_namespace.eh[0].id
  partition_count   = 1
  message_retention = 1
}

resource "azurerm_role_assignment" "app_eh" {
  count                = var.enable_event_hubs ? 1 : 0
  scope                = azurerm_eventhub_namespace.eh[0].id
  role_definition_name = "Azure Event Hubs Data Sender"
  principal_id         = azurerm_user_assigned_identity.app.principal_id
}
