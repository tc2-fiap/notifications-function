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
- **Tagged**: every row it writes carries `Source = "lambda"`, which `notifications-api` shows so an operator can tell it from a notification the cluster processed itself (`Notifications__Processor`, `../documentation/spec/notes.md` 106).
- **Idempotent**: SQS is at-least-once, so a row is *claimed* with a DynamoDB conditional put before any send. A redelivered message cannot send a second email — verified against DynamoDB Local with 20 concurrent claims and exactly one winner.
- **Partial batch failure**: a bad record is reported by id and retried alone, then dead-lettered after 5 receives; it does not fail or re-send the other nine in its batch.
- A payment event that arrives before its user's projection (two queues, no ordering) fails and is retried instead of being dropped.

## Where it runs

The same `Function` code runs in two places; which one is a deployment choice (`global.notifications.processor` and `global.aws.*` in [`orchestration`](https://github.com/tc2-fiap/orchestration)).

| | Queue | Table | What invokes the function |
|---|---|---|---|
| **AWS** | SQS | DynamoDB | the Lambda service, through the SQS trigger in `template.yaml` |
| **Local** | ElasticMQ | DynamoDB Local | the runner, `src/FiapGames.Notifications.Function.LocalRunner` |

### Local: the runner

The runner stands in for the SQS trigger. It creates the work queue, the dead-letter queue (redrive after 5 receives, like `template.yaml`) and the two tables from `DynamoSchema`, then long-polls the queue, hands each batch of up to 10 messages to `Function.HandleAsync` and deletes the ones that succeeded; a message reported in `BatchItemFailures` stays on the queue and is delivered again after the visibility timeout. The function itself is untouched: on a local table it only needs `DYNAMODB_ENDPOINT` (and fake credentials, which it supplies).

Image: `ghcr.io/tc2-fiap/notifications-function-local`, built by this repo's CI. Configuration, all through environment variables:

| Variable | Required | Default | Meaning |
|---|---|---|---|
| `SQS_ENDPOINT` | yes | | SQS endpoint (ElasticMQ), e.g. `http://elasticmq:9324` |
| `DYNAMODB_ENDPOINT` | yes | | DynamoDB endpoint (DynamoDB Local), e.g. `http://dynamodb-local:8000` |
| `NOTIFICATIONS_TABLE` | yes | | notifications table (created on start) |
| `USER_PROJECTIONS_TABLE` | yes | | user projections table (created on start) |
| `SQS_QUEUE_NAME` | no | `fiap-notifications` | work queue (created on start) |
| `SQS_DLQ_NAME` | no | `fiap-notifications-dlq` | dead-letter queue (created on start) |
| `SQS_VISIBILITY_TIMEOUT` | no | `10` | seconds before a failed message is delivered again |
| `EMAIL_PROVIDER` | no | `console` | `console` logs the e-mail, `resend` sends it (needs `RESEND_API_KEY`) |
| `NOTIFICATION_SOURCE` | no | `lambda-local` | value written in each row's `source`: `lambda` or `lambda-local`. The function itself writes `lambda` when it is unset, so on Lambda nothing is configured |
| `AWS_REGION` | no | `us-east-2` | region sent to the emulators |
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | no | `local` | the emulators ignore them; the SDK wants some |

```bash
docker network create fiap-local
docker run -d --network fiap-local --name elasticmq softwaremill/elasticmq-native
docker run -d --network fiap-local --name dynamodb-local amazon/dynamodb-local -jar DynamoDBLocal.jar -inMemory -sharedDb
docker run --rm --network fiap-local \
  -e SQS_ENDPOINT=http://elasticmq:9324 -e DYNAMODB_ENDPOINT=http://dynamodb-local:8000 \
  -e NOTIFICATIONS_TABLE=fiap-notifications -e USER_PROJECTIONS_TABLE=fiap-user-projections \
  ghcr.io/tc2-fiap/notifications-function-local
```

Send it `UserCreatedEvent` / `PaymentProcessedEvent` bodies (`events/*.json` has samples) or let `sqs-bridge` do it. In the cluster, `orchestration` starts all three containers with `global.aws.local.enabled=true`, and Docker Compose with `make local-aws`. `notifications-api` reads the same table with `DynamoLocal__ServiceUrl` (see its README).

### AWS: the Lambda

Deploy with SAM (or Terraform) as described in [Deploy to AWS](#deploy-to-aws--step-by-step) below. The function reads `NOTIFICATIONS_TABLE`, `USER_PROJECTIONS_TABLE`, `EMAIL_PROVIDER` and, for `resend`, `RESEND_API_KEY` / `RESEND_FROM_ADDRESS` from the stack; `DYNAMODB_ENDPOINT` stays unset, so the SDK talks to the real DynamoDB with the function's role. Region: the one the stack is deployed in (`us-east-2` by default).

## Test

```bash
make test        # all 34 tests, with coverage; Docker only (DynamoDB Local and ElasticMQ start themselves, through Testcontainers)
```

`scripts/test.sh` runs the suite inside a .NET SDK container (what `make test` calls). Besides the handler and e-mail unit tests, the integration tests cover the DynamoDB store (20 concurrent claims, one winner), the default constructor against DynamoDB Local with no AWS credentials, and the runner against ElasticMQ and DynamoDB Local (a good message lands in the table and leaves the queue; one the function cannot handle ends in the dead-letter queue). Without Docker they are skipped with a message. If `DYNAMODB_ENDPOINT` or `SQS_ENDPOINT` is set, that emulator is used instead of a container.

## Deploy to AWS — step by step

You need an AWS account, the [AWS CLI](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), the [SAM CLI](https://docs.aws.amazon.com/serverless-application-model/latest/developerguide/install-sam-cli.html) and Docker. **Check the current AWS Free Tier terms yourself** — Lambda, SQS and DynamoDB on-demand have free allowances, but they change.

1. **Create a budget alert first** (Billing → Budgets, e.g. US$1) so a mistake cannot become a surprise.
2. **Use an IAM identity, not the root account:** create an IAM user (or IAM Identity Center user) with permission to deploy CloudFormation, Lambda, SQS, DynamoDB, IAM and CloudWatch Logs, then `aws configure`.
3. Build and deploy:
   ```bash
   make build
   sam deploy --guided      # first time: accept the defaults from samconfig.toml (us-east-2)
   ```
   Parameters: `EmailProvider` stays `console` (emails only appear in CloudWatch Logs) unless you pass `EmailProvider=resend ResendApiKey=… `.
4. **Create the two access keys the cluster needs** (the template creates the users but deliberately no keys, so secrets never pass through CloudFormation). The user names are in the stack outputs:
   ```bash
   aws cloudformation describe-stacks --stack-name fiap-games-notifications --query "Stacks[0].Outputs" --output table
   ```
   The commands that create both keys and write them straight into a values file (mode 600, nothing printed) are in part 2 of [`AWS_DEPLOY_WALKTHROUGH.md`](https://github.com/tc2-fiap/documentation/blob/main/technical-assessment/AWS_DEPLOY_WALKTHROUGH.md). One key is for `sqs-bridge`, the other for `notifications-api`.
   Put each key pair, plus `QueueUrl`, `NotificationsTableName` and the region, into the cluster as described in [`orchestration`](https://github.com/tc2-fiap/orchestration). Never commit them.
5. Watch it work: `make logs`. Failed messages accumulate in the dead-letter queue (`DeadLetterQueueUrl` output).

**Tear down** (stops all cost): `sam delete --stack-name fiap-games-notifications`, then delete the two access keys.

### Automatic deploy from GitHub

A push to `main` that passes the tests redeploys the stack (`deploy` job in `.github/workflows/ci.yml`; decision in `notes.md` 105). It needs two secrets, `AWS_ACCESS_KEY_ID` and `AWS_SECRET_ACCESS_KEY`, of a **dedicated IAM deploy user** (CloudFormation, Lambda, SQS, DynamoDB, IAM and S3 permissions) — created in the `tc2-fiap` organization's *Settings → Secrets and variables → Actions* and shared with this repository only. Without them the job is skipped, not failed. A stack deployed by hand with a Resend key goes back to `EmailProvider=console` on the next automatic deploy (the job passes no parameter overrides). Never put these keys anywhere else.

### Is my AWS account ready to deploy?

The most common reasons these services are denied are the **region** (the account plan or an organization policy can deny them in some regions, see below) and, on a brand-new account, a verification in progress that can last up to two days. There is **no single documented "verified" command**; these are the checks, from most to least direct:

1. `export AWS_PROFILE=<your profile> && bash scripts/aws-probe.sh` — if Lambda, SQS, DynamoDB and CloudFormation all show `LIBERADO`, you can deploy. This is the strongest signal; it only reads, and creates nothing.
2. `aws account get-account-information --query AccountState --output text` — returns `PENDING_ACTIVATION`, `ACTIVE`, `SUSPENDED` or `CLOSED` ([API reference](https://docs.aws.amazon.com/accounts/latest/APIReference/API_GetAccountInformation.html)). It is **not confirmed** that `PENDING_ACTIVATION` is the same state as the console's "verification in progress" message, and the call can be denied by the same policy (the probe prints this value too).
3. CloudShell (the terminal icon in the console) opens without the "account verification is in progress" error.
4. The e-mail from AWS confirming activation. If more than about two days pass, open a case in the Support Center (account and billing support is free).


> **Full record of a real deploy, in order, with the pitfalls (region, `sam build` without a local .NET SDK — use `make build`):** [`AWS_DEPLOY_WALKTHROUGH`](https://github.com/tc2-fiap/documentation/blob/main/technical-assessment/AWS_DEPLOY_WALKTHROUGH.md).

> **Region matters.** Depending on the account plan and the organization policies, Lambda, SQS, DynamoDB and CloudFormation can be denied in some regions with `explicit deny in a service control policy`. The repository default is `us-east-2`. Probe the regions you care about with `AWS_DEFAULT_REGION=<region> bash scripts/aws-probe.sh`; the [walkthrough](https://github.com/tc2-fiap/documentation/blob/main/technical-assessment/AWS_DEPLOY_WALKTHROUGH.md) has a ready-made loop in the "Perfil e região da AWS" section.

### Optional: deploy with Terraform instead of SAM

**Terraform does not bypass whatever blocks CloudFormation.** If the probe (`bash scripts/aws-probe.sh`) shows CloudFormation, Lambda, SQS or DynamoDB as `BLOQUEADO`, `sam deploy` and `terraform apply` fail the same way: the cause is an account or organization policy, not the tool. The most common causes are the region (see above), the AWS Free plan's service restrictions ([plans and their limits](https://docs.aws.amazon.com/awsaccountbilling/latest/aboutv2/free-tier-plans.html)) and a new-account verification still in progress. Use the checks above; if the services are still denied after verification, upgrading to the Paid plan lifts the Free-plan restriction and keeps your remaining credits. Once they are allowed, SAM is the primary way to deploy, and `terraform/` stays as an optional equivalent for anyone who prefers Terraform (it has been validated but **never applied**); it defines **the same resources as `template.yaml`** (queue and dead-letter queue, two DynamoDB tables, the function, its log group, and the two least-privilege IAM users). Use **one** of the two on a given account, not both. This path needs Terraform 1.6 or newer.

```bash
export AWS_PROFILE=fiap
make tf-init       # downloads the providers
make tf-plan       # builds the package, then shows what will be created: read it
make tf-apply      # type "yes" to confirm
terraform -chdir=terraform output     # same names as the SAM stack's Outputs
```

Then continue from step 4 above (the two access keys) exactly as for SAM. **Tear down:** `make tf-destroy`.

Two things to know: the Terraform **state is a local file** (`terraform/terraform.tfstate`, ignored by git) that holds resource ids and, if you set one, the Resend key, so never commit or share it; and nothing checks that `template.yaml` and `terraform/` stay identical, so a change to one is a change to the other. See `../documentation/spec/notes.md` 104.

## Documentation

Architecture and the decision record are in the `documentation` repo — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation), `notes.md` entry on the serverless migration.
