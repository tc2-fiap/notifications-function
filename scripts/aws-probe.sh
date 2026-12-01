#!/usr/bin/env bash
# Read-only probe: asks each AWS service this stack needs a harmless "list" question and reports
# which ones the account's policies allow. Creates and changes nothing. Used to learn, before
# deploying, whether a Free-plan account blocks something the Lambda needs (notes.md 104).
#
#   export AWS_PROFILE=<your profile>
#   bash scripts/aws-probe.sh
set -uo pipefail

: "${AWS_PROFILE:?Set AWS_PROFILE first, e.g.  export AWS_PROFILE=fiap}"
export AWS_DEFAULT_REGION="${AWS_DEFAULT_REGION:-us-east-2}"
export AWS_PAGER=""   # no interactive pager: its "(END)" prompt would hang a script

probe() {
  local label="$1"; shift
  local out
  if out="$(aws "$@" 2>&1)"; then
    printf 'LIBERADO   %s\n' "$label"
  else
    local why
    if grep -q "explicit deny in a service control policy" <<< "$out"; then
      why="política da organização (SCP) nega"
    elif grep -qi "AccessDenied\|not authorized\|UnauthorizedOperation" <<< "$out"; then
      why="sem permissão: $(grep -io 'not authorized to perform: [a-z0-9:*-]*' <<< "$out" | head -1)"
    else
      why="$(head -c 110 <<< "$out" | tr '\n' ' ')"
    fi
    printf 'BLOQUEADO  %s  ->  %s\n' "$label" "$why"
  fi
}

echo "Conta e região:"
aws sts get-caller-identity --query '[Account,Arn]' --output text 2>&1 | sed 's/^/  /'
echo "  região: $AWS_DEFAULT_REGION"
state="$(aws account get-account-information --query AccountState --output text 2>&1)" \
  && echo "  estado da conta (AccountState): $state" \
  || echo "  estado da conta (AccountState): indisponível -> $(head -c 100 <<< "$state" | tr '\n' ' ')"
echo
echo "Serviços que a stack precisa:"
probe "lambda          (a função)"            lambda list-functions --max-items 1
probe "sqs             (as filas)"            sqs list-queues
probe "dynamodb        (as tabelas)"          dynamodb list-tables
probe "iam: roles      (papel da função)"     iam list-roles --max-items 1
probe "iam: users      (usuários bridge/leitor)" iam list-users --max-items 1
probe "logs            (logs da função)"      logs describe-log-groups --limit 1
echo
echo "Para comparar (já sabemos que o primeiro é bloqueado):"
probe "cloudformation  (usado pelo SAM)"      cloudformation list-stacks
probe "s3              (usado pelo SAM)"      s3api list-buckets
