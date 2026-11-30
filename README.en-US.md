**English** · [Português](README.pt-BR.md)

# FIAP Games — Notifications Function

The notifications service as an **AWS Lambda**, triggered directly by messages on an SQS queue — no container running between them. It sends the welcome and purchase emails and records every outcome in DynamoDB. Code and infrastructure-as-code (AWS SAM) live here, in their own repo, as Phase 3 requires.

```
sqs-bridge (cluster) ──▶ SQS queue ──▶ Lambda ──▶ Resend / console log
   RabbitMQ events          │  ▲ DLQ                   │
                            └──┘ after 5 failures      ▼
                                                  DynamoDB (notifications, user projections)
                                                        ▲
                                  notifications-api (cluster, read-only) ┘
```

## What it does

Same behaviour the old `notifications-api` consumers had, same dedupe keys, subjects and bodies:

- `UserCreatedEvent` → refreshes the user projection, sends the welcome email (`user-created:{UserId}`).
- `PaymentProcessedEvent` → looks up the user's address, sends the purchase-confirmed or payment-failed email (`payment-processed:{OrderId}`).
- **Idempotent**: SQS is at-least-once, so a row is *claimed* with a DynamoDB conditional put before any send. A redelivered message cannot send a second email — verified against DynamoDB Local with 20 concurrent claims and exactly one winner.
- **Partial batch failure**: a bad record is reported by id and retried alone, then dead-lettered after 5 receives; it does not fail or re-send the other nine in its batch.
- A payment event that arrives before its user's projection (two queues, no ordering) fails and is retried instead of being dropped.

## Test

```bash
make test        # unit tests, Docker only (DynamoDB store tests are skipped)
make test-live   # + the DynamoDB store tests against DynamoDB Local
```

## Deploy to AWS — step by step

You need an AWS account, the [AWS CLI](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), the [SAM CLI](https://docs.aws.amazon.com/serverless-application-model/latest/developerguide/install-sam-cli.html) and Docker. **Check the current AWS Free Tier terms yourself** — Lambda, SQS and DynamoDB on-demand have free allowances, but they change.

1. **Create a budget alert first** (Billing → Budgets, e.g. US$1) so a mistake cannot become a surprise.
2. **Use an IAM identity, not the root account:** create an IAM user (or IAM Identity Center user) with permission to deploy CloudFormation, Lambda, SQS, DynamoDB, IAM and CloudWatch Logs, then `aws configure`.
3. Build and deploy:
   ```bash
   make build
   sam deploy --guided      # first time: accept the defaults from samconfig.toml (us-east-1)
   ```
   Parameters: `EmailProvider` stays `console` (emails only appear in CloudWatch Logs) unless you pass `EmailProvider=resend ResendApiKey=… `.
4. **Create the two access keys the cluster needs** (the template creates the users but deliberately no keys, so secrets never pass through CloudFormation). The user names are in the stack outputs:
   ```bash
   aws cloudformation describe-stacks --stack-name fiap-games-notifications --query "Stacks[0].Outputs"
   aws iam create-access-key --user-name <BridgeUserName>   # → sqs-bridge
   aws iam create-access-key --user-name <ReaderUserName>   # → notifications-api
   ```
   Put each key pair, plus `QueueUrl`, `NotificationsTableName` and the region, into the cluster as described in [`orchestration`](https://github.com/tc2-fiap/orchestration). Never commit them.
5. Watch it work: `make logs`. Failed messages accumulate in the dead-letter queue (`DeadLetterQueueUrl` output).

**Tear down** (stops all cost): `sam delete --stack-name fiap-games-notifications`, then delete the two access keys.

## Documentation

Architecture and the decision record are in the `documentation` repo — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation), `notes.md` entry on the serverless migration.
