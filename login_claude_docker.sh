#!/usr/bin/env bash
# Reset the Claude CLI login of a deployed aiagent-runner (plain Docker, no Compose) and log in again.
# For servers deployed by .github/workflows/aiagent-deploy.yml, which runs the container
# aiagent-runner-<environment> with the volume aiteam_aiagent_claude_config_<environment>.
# Usage: ./login_claude_docker.sh [staging|production]   (default: staging; can be run from any directory)
# Optional: AIAGENT_RUNNER_IMAGE overrides the image used for the login (default: the runner container's image).
set -euo pipefail

if [[ $# -gt 1 || ( $# -eq 1 && "$1" != "staging" && "$1" != "production" ) ]]; then
  printf 'Usage: %s [staging|production]\n' "$0" >&2
  exit 2
fi

environment="${1:-staging}"
runner="aiagent-runner-$environment"
volume="aiteam_aiagent_claude_config_$environment"
default_image=ghcr.io/darkfactoras/darkaifactory/aiagent-runner-image:latest

if docker container inspect "$runner" >/dev/null 2>&1; then
  runner_exists=true
  image="${AIAGENT_RUNNER_IMAGE:-$(docker container inspect --format '{{.Config.Image}}' "$runner")}"
else
  runner_exists=false
  image="${AIAGENT_RUNNER_IMAGE:-$default_image}"
  printf 'Container %s not found; logging in with %s only.\n' "$runner" "$image" >&2
fi

# Same user, hardening and CLI settings as the deployed runner.
run_args=(
  --rm
  --cap-drop ALL
  --security-opt no-new-privileges:true
  --env HOME=/tmp
  --env CLAUDE_CONFIG_DIR=/claude-config
  --volume "$volume:/claude-config"
)

# Stop the runner (kept, so it restarts with the deploy's settings) so nothing uses the login meanwhile.
if [[ "$runner_exists" == true ]]; then
  docker stop --time 60 "$runner"
fi

# The stopped container still references the volume, so it cannot be removed: empty it instead.
docker run "${run_args[@]}" --entrypoint find "$image" /claude-config -mindepth 1 -delete

# Log in and store the session in the volume.
docker run "${run_args[@]}" -it --entrypoint claude "$image" auth login

if [[ "$runner_exists" != true ]]; then
  printf 'Login stored in %s. Run aiagent-deploy.yml for %s to start the runner.\n' "$volume" "$environment"
  exit 0
fi

docker start "$runner"

for _ in $(seq 1 30); do
  status="$(docker container inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{end}}' "$runner")"
  if [[ "$status" == healthy ]]; then
    printf '%s is healthy.\n' "$runner"
    exit 0
  fi
  if [[ "$(docker container inspect --format '{{.State.Running}}' "$runner")" != true ]]; then
    break
  fi
  sleep 5
done

printf '%s did not become healthy (status: %s).\n' "$runner" "${status:-unknown}" >&2
docker logs --tail 100 "$runner" >&2
exit 1
