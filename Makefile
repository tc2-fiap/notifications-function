.PHONY: build test validate deploy logs tf-init tf-plan tf-apply tf-destroy

build:        ## publish the function into build/function (needs Docker only)
	./scripts/build.sh

test:         ## all tests with coverage; the DynamoDB store tests start DynamoDB Local themselves (needs Docker)
	./scripts/test.sh


validate:     ## lint template.yaml (needs the SAM CLI)
	sam validate --lint

deploy: build ## deploy the stack (needs the SAM CLI and AWS credentials)
	sam deploy

logs:         ## tail the function's CloudWatch logs
	sam logs --stack-name fiap-games-notifications --tail

# --- Terraform: an optional equivalent of template.yaml (validated, never applied; it does not bypass whatever denies CloudFormation on a new AWS account, notes.md 104) ---
tf-init:      ## download the Terraform providers
	terraform -chdir=terraform init

tf-plan: build ## show what Terraform would create (needs AWS credentials)
	terraform -chdir=terraform plan

tf-apply: build ## create the stack with Terraform (asks for confirmation)
	terraform -chdir=terraform apply

tf-destroy:   ## delete everything Terraform created (stops all cost)
	terraform -chdir=terraform destroy
