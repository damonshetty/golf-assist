# Example values only. Copy to a git-ignored *.tfvars file. Never commit a real subscription id.
# Do not apply until the existing resources have been imported (see IMPORT.md) and Damon has said yes.

subscription_id             = "00000000-0000-0000-0000-000000000000"
alert_email                 = "you@example.com"
monthly_budget_gbp          = 10
budget_alert_thresholds     = [50, 80, 100]
subscription_budget_name    = "ukgolfmap-monthly"
shared_resource_group_name  = "rg-shared-uk-south"
site_resource_group_name    = "rg-ukgolfmap-uk-south"
foundry_account_name        = "aif-shared-uksouth-damon"
foundry_project_name        = "ukgolfmap"
openai_chat_capacity        = 10 # set to the portal TPM / 1000 if it is 20
openai_embedding_capacity   = 10
auto_stop_threshold_percent = 100
enable_event_hubs           = false
enable_claude_foundry       = false
use_claude_chat             = false
# Daytime only: 1 replica from 07:00 to 23:00 Europe/London, and zero overnight.
# Off by default so an apply without this flag changes nothing on the app.
# Do not terraform-apply the live site stack until it has been imported (see IMPORT.md).
# daytime_warm              = true
