# Terraform for Golf Assist on Azure. Validated with `terraform validate` only.
# Damon has created the shared Foundry account and a £10 subscription budget. Do not run plan or apply
# against Azure until the existing resources have been imported (IMPORT.md) and he has said yes.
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
