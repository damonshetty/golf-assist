# Terraform skeleton for the Phase 1 Azure deployment. Validated with `terraform validate` only.
# NEVER applied in Phase 0: there is no Azure subscription yet and nothing may be spent without Damon's go-ahead.
terraform {
  required_version = ">= 1.9"
  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.0"
    }
  }
  # Remote state (Azure Storage) is configured at init time in Phase 1; no backend is committed.
}

provider "azurerm" {
  features {
    key_vault {
      purge_soft_delete_on_destroy = false
    }
  }
  subscription_id = var.subscription_id
}
