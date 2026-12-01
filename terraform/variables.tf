variable "region" {
  description = "AWS region. Must offer the dotnet10 Lambda runtime."
  type        = string
  default     = "us-east-2"
}

variable "name" {
  description = "Prefix for every resource name. Also the stack-equivalent identity: change it to run a second copy side by side."
  type        = string
  default     = "fiap-games-notifications"
}

variable "email_provider" {
  description = "console only logs the email (CloudWatch Logs); resend sends it for real."
  type        = string
  default     = "console"

  validation {
    condition     = contains(["console", "resend"], var.email_provider)
    error_message = "email_provider must be \"console\" or \"resend\"."
  }
}

variable "resend_api_key" {
  description = "Only used when email_provider is resend. Sensitive in plan output, but it ends up in the function's environment AND in the Terraform state file, so keep the state out of git (the .gitignore already does)."
  type        = string
  default     = ""
  sensitive   = true
}

variable "resend_from_address" {
  type    = string
  default = "onboarding@resend.dev"
}

variable "package_dir" {
  description = "Directory holding the published function (produced by `make build`)."
  type        = string
  default     = "../build/function"
}
