output "resource_group" {
  value = azurerm_resource_group.rg.name
}

output "fqdn" {
  description = "Private demo URL (still needs X-GolfAssist-Token). No custom domain is attached."
  value       = azurerm_container_app.api.ingress[0].fqdn
}

output "healthz" {
  value = "https://${azurerm_container_app.api.ingress[0].fqdn}/healthz"
}

output "registry" {
  value = local.registry_server
}

output "uses_acr" {
  value = var.use_acr
}
