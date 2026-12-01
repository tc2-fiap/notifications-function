# Same names as the SAM stack's Outputs, so the README steps and orchestration's values read the same.
output "QueueUrl" {
  description = "The sqs-bridge sends here."
  value       = aws_sqs_queue.notifications.url
}

output "DeadLetterQueueUrl" {
  value = aws_sqs_queue.dlq.url
}

output "NotificationsTableName" {
  description = "Read by notifications-api (read-only)."
  value       = aws_dynamodb_table.notifications.name
}

output "UserProjectionsTableName" {
  value = aws_dynamodb_table.user_projections.name
}

output "BridgeUserName" {
  description = "IAM user the sqs-bridge authenticates as (create an access key for it)."
  value       = aws_iam_user.bridge.name
}

output "ReaderUserName" {
  description = "IAM user notifications-api authenticates as (create an access key for it)."
  value       = aws_iam_user.reader.name
}

output "FunctionName" {
  value = aws_lambda_function.notifications.function_name
}
