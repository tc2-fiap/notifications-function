# The same resources as ../template.yaml (AWS SAM), for accounts where CloudFormation is not
# available -- notably the AWS Free plan, whose service control policy denies it (documentation
# notes.md 104). Keep the two in step: a change to one is a change to the other.

locals {
  function_name = var.name
}

# --- Messaging ---------------------------------------------------------------------------------
# Messages that fail max_receive_count times land here instead of being lost or retried forever.
resource "aws_sqs_queue" "dlq" {
  name                      = "${var.name}-dlq"
  message_retention_seconds = 1209600 # 14 days, the maximum
  sqs_managed_sse_enabled   = true    # encrypted at rest with an SQS-owned key (free)
}

resource "aws_sqs_queue" "notifications" {
  name = var.name
  # Must be >= the function timeout (AWS recommends 6x). It is also the retry delay for a failed
  # record, such as a payment event that raced its UserCreatedEvent.
  visibility_timeout_seconds = 90
  sqs_managed_sse_enabled    = true

  redrive_policy = jsonencode({
    deadLetterTargetArn = aws_sqs_queue.dlq.arn
    maxReceiveCount     = 5
  })
}

# --- Storage -----------------------------------------------------------------------------------
# On-demand billing: nothing to provision, nothing billed while idle.
resource "aws_dynamodb_table" "notifications" {
  name         = var.name
  billing_mode = "PAY_PER_REQUEST"
  hash_key     = "DedupeKey"

  attribute {
    name = "DedupeKey"
    type = "S"
  }
  attribute {
    name = "ListKey"
    type = "S"
  }
  attribute {
    name = "CreatedAtUtc"
    type = "S"
  }
  attribute {
    name = "OrderId"
    type = "S"
  }

  # "All notifications, newest first" without a Scan: one constant partition.
  global_secondary_index {
    name            = "by-created"
    projection_type = "ALL"

    key_schema {
      attribute_name = "ListKey"
      key_type       = "HASH"
    }
    key_schema {
      attribute_name = "CreatedAtUtc"
      key_type       = "RANGE"
    }
  }

  # One order's notifications. Welcome rows carry no OrderId, so they never enter it.
  global_secondary_index {
    name            = "by-order"
    projection_type = "ALL"

    key_schema {
      attribute_name = "OrderId"
      key_type       = "HASH"
    }
    key_schema {
      attribute_name = "CreatedAtUtc"
      key_type       = "RANGE"
    }
  }
}

resource "aws_dynamodb_table" "user_projections" {
  name         = "${var.name}-user-projections"
  billing_mode = "PAY_PER_REQUEST"
  hash_key     = "UserId"

  attribute {
    name = "UserId"
    type = "S"
  }
}

# --- Compute -----------------------------------------------------------------------------------
resource "aws_cloudwatch_log_group" "function" {
  name              = "/aws/lambda/${local.function_name}"
  retention_in_days = 14
}

data "archive_file" "function" {
  type        = "zip"
  source_dir  = var.package_dir
  output_path = "${path.module}/.build/function.zip"
}

data "aws_iam_policy_document" "lambda_assume" {
  statement {
    actions = ["sts:AssumeRole"]
    principals {
      type        = "Service"
      identifiers = ["lambda.amazonaws.com"]
    }
  }
}

resource "aws_iam_role" "function" {
  name               = "${var.name}-function"
  assume_role_policy = data.aws_iam_policy_document.lambda_assume.json
}

# Least privilege: item reads/writes on the two tables, receive/delete on this one queue, and
# writing to its own log group. Nothing else.
data "aws_iam_policy_document" "function" {
  statement {
    sid     = "Tables"
    actions = ["dynamodb:GetItem", "dynamodb:PutItem", "dynamodb:UpdateItem", "dynamodb:DeleteItem"]
    resources = [
      aws_dynamodb_table.notifications.arn,
      aws_dynamodb_table.user_projections.arn,
    ]
  }
  statement {
    sid       = "Queue"
    actions   = ["sqs:ReceiveMessage", "sqs:DeleteMessage", "sqs:GetQueueAttributes", "sqs:ChangeMessageVisibility"]
    resources = [aws_sqs_queue.notifications.arn]
  }
  statement {
    sid       = "Logs"
    actions   = ["logs:CreateLogStream", "logs:PutLogEvents"]
    resources = ["${aws_cloudwatch_log_group.function.arn}:*"]
  }
}

resource "aws_iam_role_policy" "function" {
  name   = "function"
  role   = aws_iam_role.function.id
  policy = data.aws_iam_policy_document.function.json
}

resource "aws_lambda_function" "notifications" {
  function_name    = local.function_name
  role             = aws_iam_role.function.arn
  runtime          = "dotnet10"
  architectures    = ["arm64"]
  handler          = "FiapGames.Notifications.Function::FiapGames.Notifications.Function.Function::HandleAsync"
  filename         = data.archive_file.function.output_path
  source_code_hash = data.archive_file.function.output_base64sha256
  memory_size      = 256
  timeout          = 15

  logging_config {
    log_format = "Text"
    log_group  = aws_cloudwatch_log_group.function.name
  }

  environment {
    variables = {
      NOTIFICATIONS_TABLE    = aws_dynamodb_table.notifications.name
      USER_PROJECTIONS_TABLE = aws_dynamodb_table.user_projections.name
      EMAIL_PROVIDER         = var.email_provider
      "RESEND_API_KEY"       = var.resend_api_key
      RESEND_FROM_ADDRESS    = var.resend_from_address
    }
  }

  # The log group must exist (and carry its retention) before the function first logs into it.
  depends_on = [aws_iam_role_policy.function, aws_cloudwatch_log_group.function]
}

resource "aws_lambda_event_source_mapping" "from_queue" {
  event_source_arn                   = aws_sqs_queue.notifications.arn
  function_name                      = aws_lambda_function.notifications.arn
  batch_size                         = 10
  maximum_batching_window_in_seconds = 5

  # A failed record is retried on its own instead of failing the whole batch.
  function_response_types = ["ReportBatchItemFailures"]

  # Caps parallel invocations: protects the email provider's rate limit and a new account's small
  # concurrency quota. 2 is the minimum SQS allows.
  scaling_config {
    maximum_concurrency = 2
  }
}

# --- Access for the cluster --------------------------------------------------------------------
# Two IAM users, each able to do exactly one thing. They have no access keys here: create them by
# hand (see the README) so the secrets never pass through Terraform state.
resource "aws_iam_user" "bridge" {
  name = "${var.name}-bridge"
}

data "aws_iam_policy_document" "bridge" {
  statement {
    actions   = ["sqs:SendMessage", "sqs:GetQueueUrl"]
    resources = [aws_sqs_queue.notifications.arn]
  }
}

resource "aws_iam_user_policy" "bridge" {
  name   = "send-to-notifications-queue"
  user   = aws_iam_user.bridge.name
  policy = data.aws_iam_policy_document.bridge.json
}

resource "aws_iam_user" "reader" {
  name = "${var.name}-reader"
}

data "aws_iam_policy_document" "reader" {
  statement {
    actions = ["dynamodb:GetItem", "dynamodb:Query"]
    resources = [
      aws_dynamodb_table.notifications.arn,
      "${aws_dynamodb_table.notifications.arn}/index/*",
    ]
  }
}

resource "aws_iam_user_policy" "reader" {
  name   = "read-notifications"
  user   = aws_iam_user.reader.name
  policy = data.aws_iam_policy_document.reader.json
}
