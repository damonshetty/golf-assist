# Private Golf Assist Container App. Validated with `terraform validate` only.
# Do not run plan or apply until Damon has approved the cost and this stack.
terraform {
  required_version = ">= 1.9"
  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.0"
    }
  }
}

provider "azurerm" {
  features {}
  subscription_id = var.subscription_id
}
