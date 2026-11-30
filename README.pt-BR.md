[English](README.en-US.md) · **Português**

# FIAP Games — Notifications Function

O serviço de notificações como uma **AWS Lambda**, acionada diretamente por mensagens de uma fila SQS — sem container rodando entre elas. Envia os e-mails de boas-vindas e de compra e registra cada resultado no DynamoDB. O código e a infraestrutura como código (AWS SAM) ficam aqui, em repositório próprio, como a Fase 3 exige.

```
sqs-bridge (cluster) ──▶ fila SQS ──▶ Lambda ──▶ Resend / log no console
  eventos do RabbitMQ      │  ▲ DLQ                   │
                           └──┘ após 5 falhas         ▼
                                                DynamoDB (notificações, projeções de usuário)
                                                      ▲
                                notifications-api (cluster, somente leitura) ┘
```

## O que faz

O mesmo comportamento dos antigos consumers do `notifications-api`, com as mesmas chaves de deduplicação, assuntos e corpos:

- `UserCreatedEvent` → atualiza a projeção do usuário e envia o e-mail de boas-vindas (`user-created:{UserId}`).
- `PaymentProcessedEvent` → busca o endereço do usuário e envia o e-mail de compra confirmada ou de pagamento recusado (`payment-processed:{OrderId}`).
- **Idempotente**: o SQS entrega pelo menos uma vez, então uma linha é *reivindicada* com um put condicional no DynamoDB antes de qualquer envio. Uma mensagem reentregue não consegue enviar um segundo e-mail — verificado contra o DynamoDB Local com 20 reivindicações concorrentes e exatamente uma vencedora.
- **Falha parcial de lote**: um registro ruim é reportado por id e reprocessado sozinho, indo para a fila de mensagens mortas após 5 recebimentos; ele não falha nem reenvia as outras nove do lote.
- Um evento de pagamento que chega antes da projeção do seu usuário (duas filas, sem ordem entre elas) falha e é reprocessado em vez de descartado.

## Testar

```bash
make test        # testes unitários, só Docker (os testes do store DynamoDB são pulados)
make test-live   # + os testes do store DynamoDB contra o DynamoDB Local
```

## Implantar na AWS — passo a passo

Você precisa de uma conta AWS, do [AWS CLI](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), do [SAM CLI](https://docs.aws.amazon.com/serverless-application-model/latest/developerguide/install-sam-cli.html) e do Docker. **Confira você mesmo os termos atuais do Free Tier da AWS** — Lambda, SQS e DynamoDB sob demanda têm franquias gratuitas, mas elas mudam.

1. **Crie um alerta de orçamento antes** (Billing → Budgets, por exemplo US$ 1), para que um erro não vire surpresa.
2. **Use uma identidade IAM, não a conta raiz:** crie um usuário IAM (ou do IAM Identity Center) com permissão para implantar CloudFormation, Lambda, SQS, DynamoDB, IAM e CloudWatch Logs, e rode `aws configure`.
3. Compile e implante:
   ```bash
   make build
   sam deploy --guided      # na primeira vez: aceite os padrões do samconfig.toml (us-east-1)
   ```
   Parâmetros: `EmailProvider` fica `console` (os e-mails só aparecem no CloudWatch Logs) a menos que você passe `EmailProvider=resend ResendApiKey=…`.
4. **Crie as duas chaves de acesso de que o cluster precisa** (o template cria os usuários, mas de propósito não cria chaves, para que segredos não passem pelo CloudFormation). Os nomes dos usuários estão nas saídas da stack:
   ```bash
   aws cloudformation describe-stacks --stack-name fiap-games-notifications --query "Stacks[0].Outputs"
   aws iam create-access-key --user-name <BridgeUserName>   # → sqs-bridge
   aws iam create-access-key --user-name <ReaderUserName>   # → notifications-api
   ```
   Coloque cada par de chaves, mais `QueueUrl`, `NotificationsTableName` e a região, no cluster conforme descrito em [`orchestration`](https://github.com/tc2-fiap/orchestration). Nunca faça commit delas.
5. Acompanhe: `make logs`. Mensagens que falham se acumulam na fila de mensagens mortas (saída `DeadLetterQueueUrl`).

**Desmontar** (zera o custo): `sam delete --stack-name fiap-games-notifications` e apague as duas chaves de acesso.

## Documentação

A arquitetura e o registro de decisões estão no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation), entrada do `notes.md` sobre a migração serverless.
