#!/usr/bin/env bash
set -euo pipefail

command -v curl >/dev/null
app=(--resource-group "${AZURE_RESOURCE_GROUP:?}" --name "${AZURE_WEBAPP_NAME:?}")
host=$(az webapp show "${app[@]}" --query defaultHostName --output tsv)
url="https://${host:?Missing App Service hostname}/health"
expected="Healthy ${GITHUB_SHA:?} 200"

wait_for_health() {
  local deadline=$((SECONDS + 360)) response
  while (( SECONDS < deadline )); do
    # Azure can still route traffic to the previous worker during deployment.
    if response=$(curl --silent --show-error --connect-timeout 5 --max-time 10 \
        --max-filesize 4096 --write-out ' %{http_code}' "$url"); then
      if [[ $response == "$expected" ]]; then
        echo "Verified healthy API at commit $GITHUB_SHA."
        return 0
      fi
      echo "Waiting for the deployed revision to be healthy (HTTP ${response: -3})."
    else
      echo "Health request failed. Waiting for the API to start."
    fi
    sleep 10
  done
  return 1
}

if ! wait_for_health; then
  echo "::warning::API did not become healthy within six minutes. Restarting $AZURE_WEBAPP_NAME once."
  az webapp restart "${app[@]}" --only-show-errors
  if ! wait_for_health; then
    echo "::error::API failed verification after restart. Check App Service startup logs for $AZURE_WEBAPP_NAME."
    exit 1
  fi
fi
