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
- **Etiquetada**: toda linha que ela grava leva `Source = "lambda"`, que o `notifications-api` mostra para o operador distinguir de uma notificação que o próprio cluster processou (`Notifications__Processor`, `../documentation/spec/notes.md` 106).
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
   sam deploy --guided      # na primeira vez: aceite os padrões do samconfig.toml (us-east-2)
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

### Deploy automático pelo GitHub

Um push na `main` que passe nos testes reimplanta a stack (job `deploy` em `.github/workflows/ci.yml`; decisão no `notes.md` 105). Precisa de dois segredos, `AWS_ACCESS_KEY_ID` e `AWS_SECRET_ACCESS_KEY`, de um **usuário IAM de deploy dedicado** (permissões de CloudFormation, Lambda, SQS, DynamoDB, IAM e S3) — criados em *Settings → Secrets and variables → Actions* da organização `tc2-fiap` e compartilhados só com este repositório. Sem eles o job é pulado, não falha. Uma stack implantada à mão com chave do Resend volta a `EmailProvider=console` no próximo deploy automático (o job não passa sobrescritas de parâmetros). Não coloque essas chaves em nenhum outro lugar.

### Minha conta AWS está pronta para implantar?

O motivo mais comum para esses serviços serem negados é a **região** (uma conta do plano gratuito é atribuída a uma só, veja abaixo); uma conta recém-criada também pode ficar até dois dias em verificação, e nesse período eles podem ser negados. **Não existe um comando documentado que diga "verificada"**; estas são as verificações, da mais direta à menos direta:

1. `export AWS_PROFILE=<seu perfil> && bash scripts/aws-probe.sh` — se Lambda, SQS, DynamoDB e CloudFormation aparecerem todos como `LIBERADO`, dá para implantar. É o sinal mais forte; ele só lê e não cria nada.
2. `aws account get-account-information --query AccountState --output text` — devolve `PENDING_ACTIVATION`, `ACTIVE`, `SUSPENDED` ou `CLOSED` ([referência da API](https://docs.aws.amazon.com/accounts/latest/APIReference/API_GetAccountInformation.html)). **Não está confirmado** que `PENDING_ACTIVATION` seja o mesmo estado da mensagem "verification in progress" do console, e a chamada pode ser negada pela mesma política (a sonda também imprime esse valor).
3. O CloudShell (o ícone de terminal no console) abre sem o erro "account verification is in progress".
4. O e-mail da AWS confirmando a ativação. Se passarem mais de uns dois dias, abra um caso no Support Center (o suporte de conta e cobrança é gratuito).


> **Registro completo de um deploy real, em ordem, com as armadilhas (região, `sam build` sem SDK .NET local — use `make build`):** [`AWS_DEPLOY_WALKTHROUGH`](https://github.com/tc2-fiap/documentation/blob/main/technical-assessment/AWS_DEPLOY_WALKTHROUGH.pt-BR.md).

> **A região importa.** Uma conta do plano gratuito fica atribuída a uma região (aparece no console, por exemplo *us-east-2 (Ohio)*); em qualquer outra, Lambda, SQS, DynamoDB e CloudFormation são negados com `explicit deny in a service control policy`. Os padrões aqui são `us-east-2`. Teste a sua com `AWS_DEFAULT_REGION=<região> bash scripts/aws-probe.sh`. Veja `../documentation/spec/notes.md` 104.

### Opcional: implantar com Terraform em vez do SAM

**O Terraform não contorna o que estiver bloqueando o CloudFormation numa conta AWS recém-criada.** Na conta em que isto foi construído, uma política de controle de serviço negou o CloudFormation **e** Lambda, SQS e DynamoDB (`bash scripts/aws-probe.sh` mostra o que a sua conta permite), então o `sam deploy` e o `terraform apply` falhariam os dois. A causa **ainda não é conhecida**: ou as restrições de serviço do plano gratuito da AWS ([planos e seus limites](https://docs.aws.amazon.com/awsaccountbilling/latest/aboutv2/free-tier-plans.html)), ou uma verificação de conta nova ainda em andamento (o CloudShell disse "account verification is in progress ... up to two days for new accounts"). Use as verificações acima; se os serviços continuarem negados depois da verificação, o upgrade para o plano Paid remove a política do plano gratuito e mantém os créditos restantes. Quando estiverem liberados, o SAM é o caminho principal, e o `terraform/` fica como equivalente opcional para quem preferir Terraform (foi validado, mas **nunca aplicado**); ele define **os mesmos recursos do `template.yaml`** (fila e fila de mensagens mortas, duas tabelas DynamoDB, a função, o grupo de logs e os dois usuários IAM de menor privilégio). Use **um** dos dois numa mesma conta, não os dois. Este caminho exige o Terraform 1.6 ou mais novo.

```bash
export AWS_PROFILE=fiap
make tf-init       # baixa os provedores
make tf-plan       # compila o pacote e mostra o que será criado: leia
make tf-apply      # digite "yes" para confirmar
terraform -chdir=terraform output     # mesmos nomes das saídas (Outputs) da stack SAM
```

Depois continue do passo 4 acima (as duas chaves de acesso) exatamente como no SAM. **Para desmontar:** `make tf-destroy`.

Duas coisas para saber: o **estado do Terraform é um arquivo local** (`terraform/terraform.tfstate`, ignorado pelo git) que guarda ids de recursos e, se você definir uma, a chave do Resend, então nunca faça commit nem o compartilhe; e nada verifica que o `template.yaml` e o `terraform/` continuam idênticos, então uma mudança em um é uma mudança no outro. Ver `../documentation/spec/notes.md` 104.

## Documentação

A arquitetura e o registro de decisões estão no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation), entrada do `notes.md` sobre a migração serverless.
