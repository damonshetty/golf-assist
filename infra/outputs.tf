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

output "foundry_account_name" {
  value = var.enable_openai ? azurerm_cognitive_account.foundry[0].name : null
}

output "foundry_openai_endpoint" {
  value = var.enable_openai ? "https://${azurerm_cognitive_account.foundry[0].custom_subdomain_name}.services.ai.azure.com/" : null
}

output "shared_resource_group" {
  value = azurerm_resource_group.shared.name
}

output "site_resource_group" {
  value = azurerm_resource_group.rg.name
}

output "claude_foundry_enabled" {
  value = var.enable_claude_foundry
}

output "claude_foundry_account_name" {
  value = var.enable_claude_foundry ? azurerm_cognitive_account.claude[0].name : null
}

output "claude_foundry_endpoint" {
  value = var.enable_claude_foundry ? "https://${azurerm_cognitive_account.claude[0].custom_subdomain_name}.services.ai.azure.com/anthropic" : null
}
