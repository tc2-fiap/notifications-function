.PHONY: build test test-live validate deploy logs

build:        ## publish the function into build/function (needs Docker only)
	./scripts/build.sh

test:         ## unit tests (DynamoDB store tests are skipped)
	./scripts/test.sh

test-live:    ## unit tests + the DynamoDB store tests against DynamoDB Local
	LIVE=1 ./scripts/test.sh

validate:     ## lint template.yaml (needs the SAM CLI)
	sam validate --lint

deploy: build ## deploy the stack (needs the SAM CLI and AWS credentials)
	sam deploy

logs:         ## tail the function's CloudWatch logs
	sam logs --stack-name fiap-games-notifications --tail
