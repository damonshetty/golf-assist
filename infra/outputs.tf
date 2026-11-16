output "api_url" {
  value = "https://${azurerm_container_app.api.ingress[0].fqdn}"
}

output "mcp_url" {
  value = "https://${azurerm_container_app.api.ingress[0].fqdn}/mcp"
}

output "service_bus_queues" {
  value = { for k, q in azurerm_servicebus_queue.q : k => "${q.name} (DLQ: ${q.name}/$DeadLetterQueue)" }
}

output "event_hubs_enabled" {
  value = var.enable_event_hubs
}
