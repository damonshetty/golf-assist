# Example values only. Copy to a git-ignored *.tfvars file in Phase 1. Never commit real values.
subscription_id             = "00000000-0000-0000-0000-000000000000"
alert_email                 = "alerts@example.invalid"
monthly_budget_gbp          = 10  # starting budget with alerts, not a hard ceiling
auto_stop_threshold_percent = 100 # raise (e.g. 150) once we see the value we get
enable_event_hubs           = false
