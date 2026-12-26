# Claude Code in a Docker container: setup and login

This is a handoff for a Claude task in another project that needs the same setup. You do not need access to the
DarkAIFactory repository: the templates below are complete. [Source files](#source-files-in-darkaifactory) lists
where each part comes from.

## How it works

1. The image installs the Claude Code CLI with npm and runs as a non-root user.
2. `CLAUDE_CONFIG_DIR=/claude-config` makes the CLI keep its login and state there instead of in `~/.claude`.
3. A named Docker volume is mounted at `/claude-config`, so the login survives restarts, rebuilds and new images.
4. A person logs in once per environment by running `claude auth login` in a temporary container that mounts the
   same volume.
5. The service then starts `claude -p` for each job. The CLI reads the login from the volume and refreshes it there.

The login is a Claude subscription login (OAuth), not an API key. No credential is in the image, the compose file,
`.env` or CI.

```text
login container (temporary) -- claude auth login --> volume: /claude-config/.credentials.json
                                                          |
agent container (long-running) -- claude -p <-------------+  (reads and refreshes the login)
```

## 1. Dockerfile

Adapt the base image. This one already has a non-root user, `node`.

```dockerfile
FROM node:22-bookworm-slim
RUN apt-get update \
    && apt-get install --yes --no-install-recommends bash ca-certificates curl git \
    && npm install --global --no-fund --no-audit @anthropic-ai/claude-code \
    && npm cache clean --force \
    && rm -rf /var/lib/apt/lists/*
ENV DISABLE_AUTOUPDATER=1 \
    CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1 \
    CLAUDE_CONFIG_DIR=/claude-config
RUN mkdir -p /workspaces /claude-config && chown node:node /workspaces /claude-config
USER node
WORKDIR /workspaces
# Replace with your service.
CMD ["sleep", "infinity"]
```

- **Create and `chown` `/claude-config` before `USER`.** Docker copies the directory's ownership to a new, empty
  named volume. Without this the volume belongs to root and the login cannot be saved.
- **Run as non-root.** Claude Code refuses `bypassPermissions` as root.
- **The auto-updater is off,** so the CLI version changes only when the image is rebuilt. The npm install is
  unpinned; use `@anthropic-ai/claude-code@<version>` for reproducible builds.

## 2. docker-compose.yml

```yaml
services:
  agent:
    build: .
    restart: unless-stopped
    init: true
    environment:
      HOME: /tmp
      CLAUDE_CONFIG_DIR: /claude-config
    volumes:
      - claude_config:/claude-config
      - workspaces:/workspaces
    security_opt:
      - no-new-privileges:true
    cap_drop:
      - ALL

volumes:
  claude_config:
    name: ${CLAUDE_CONFIG_VOLUME_NAME:-myproject_claude_config}
  workspaces:
```

- **Change `myproject`.** The fixed volume name is shared by everything on the Docker host that uses it, and the
  login script deletes that volume.
- **Mount the volume read-write.** The CLI refreshes its token and writes session state there.
- **Mount it only in the container that runs `claude`.** Give that container no database configuration or other
  secrets it does not need.

## 3. Log in

Save as `login_claude.sh` next to `docker-compose.yml`, then run `chmod +x login_claude.sh`. It **deletes the
existing login** and everything else in the volume, then logs in again.

```bash
#!/usr/bin/env bash
# Reset the Claude login in the agent's volume and log in again. Requires docker compose and jq.
set -euo pipefail
cd "$(dirname "$0")"

service=agent
volume_key=claude_config

# Ask Compose for the real name, so overrides in .env are respected.
volume="$(docker compose config --format json \
  | jq -er --arg key "$volume_key" '.volumes[$key].name | strings | select(length > 0)')"

docker compose rm --stop --force "$service"   # a volume in use cannot be removed
docker volume rm --force "$volume"
docker compose run --rm -it --entrypoint claude "$service" auth login   # recreates the volume
docker compose up -d "$service"
```

Run `docker compose build`, then `./login_claude.sh`. **A person must run it in a real terminal**: a Claude task
cannot finish this step, so ask the user to do it. The CLI prints a URL; they open it in a browser on any machine,
approve, and paste the code back into the terminal if asked.

`auth login` uses a Claude subscription by default. `--console` selects Anthropic Console (API billing) and `--sso`
selects SSO.

### On a server without Compose

Use the same image, user, `HOME`, `CLAUDE_CONFIG_DIR` and volume as the deployed container:

```sh
docker run --rm -it --entrypoint claude \
  --cap-drop ALL --security-opt no-new-privileges:true \
  --env HOME=/tmp --env CLAUDE_CONFIG_DIR=/claude-config \
  --volume myproject_claude_config_production:/claude-config \
  <image> auth login
docker restart <agent-container>
```

Use one volume and one login per environment (`..._staging`, `..._production`). The deploy pipeline should create
the volume if it is missing and warn that a login is needed. It must never delete the volume or try to log in.

To reset a login here, stop the container and empty the volume first. A stopped container still references its
volume, so `docker volume rm` fails; DarkAIFactory runs `find /claude-config -mindepth 1 -delete` in a temporary
container instead.

## 4. Verify

```sh
docker compose exec agent claude auth status   # exit code 0 = logged in; output includes account details
docker compose exec agent claude -p "Reply with OK"
docker compose up -d --force-recreate agent    # then repeat the status check: the login must survive
```

`auth status` checks that a login is stored; the `claude -p` call proves that it works. A `/health` endpoint that
does not call Claude stays healthy without a login, as DarkAIFactory's does.

## 5. Call Claude from the service

Start the CLI as a child process, without a shell, in the job's workspace, and send the prompt on stdin.

Read-only job:

```sh
claude -p --output-format stream-json --verbose --permission-mode default \
  --allowedTools Read --allowedTools Glob --allowedTools Grep \
  --disallowedTools Bash --disallowedTools Edit --disallowedTools MultiEdit \
  --disallowedTools Write --disallowedTools NotebookEdit
```

Job that may change files:

```sh
claude -p --output-format stream-json --verbose --permission-mode bypassPermissions \
  --disallowedTools "Bash(git push:*)" --disallowedTools "Bash(gh:*)"
```

- Add `--model <model>` to choose a model; otherwise the CLI uses its default.
- If you pass the prompt as an argument, put `--` before it. Otherwise `--disallowedTools` consumes it.
- Output is one JSON event per line. The final `result` event has the answer, usage and duration. Check both the
  exit code and `is_error`.
- Remove `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN` and `CLAUDE_CODE_OAUTH_TOKEN` from the child environment so
  they cannot override the stored login. Remove Git, Jira and other secrets too. DarkAIFactory pushes and opens pull
  requests from a separate container.
- Check that the workspace path, with symlinks resolved, is below the workspace root.
- Limit concurrent jobs. They all share one account's rate limits.

## Security

- Treat the volume as a password. Do not commit, print, copy into an image or back up `.credentials.json` openly.
- With `bypassPermissions`, Claude can run shell commands as the user that owns the login, so it can read the
  credentials. Deny rules for `git push` and `gh` are a guard, not a security boundary. Only run trusted input, or
  isolate the container further.
- Do not copy the login from a developer's machine. On macOS it is in the Keychain, not in a file.

## Troubleshooting

| Symptom | Likely cause and fix |
| --- | --- |
| Not logged in after a restart | The volume is missing, or its name or `CLAUDE_CONFIG_DIR` differs between login and service. Compare `docker inspect` with the login command. |
| Permission denied in `/claude-config` | The volume is owned by root, or login ran as another user. Fix the `chown` in the image, then recreate the volume. A bind mount does not get the image's ownership. |
| `bypassPermissions` is refused | The container runs as root. Set `USER`. |
| Login command fails without a prompt | There is no interactive terminal. Run it directly, not from CI or an agent. |
| `volume is in use` | A container still references it. Remove the container, or empty the volume instead. |
| Login worked, then stopped | It was revoked or expired, or the volume is read-only. Check the mount, then log in again. |
| An API key is used instead of the subscription | `ANTHROPIC_API_KEY` or a token variable is set in the container. Remove it. |

## Checklist for the new project

1. Add the Dockerfile parts and create the config directory with the right owner.
2. Add the named volume, with a name unique to the project.
3. Add the login script and build the image.
4. Ask the user to run the login script.
5. Verify, including after recreating the container.
6. Document the login step in the project's README, once per environment.

## Source files in DarkAIFactory

| File | Contains |
| --- | --- |
| `aiteam/aiagent/Dockerfile` | CLI install, environment, `/claude-config` ownership, `app` user |
| `aiteam/docker-compose.yml` | `aiagent-runner` service and `aiteam_aiagent_claude_config` volume |
| `login_claude.sh`, `login_claude.cmd` | Local login with Compose (macOS/Linux, Windows) |
| `login_claude_docker.sh` | Login on a deployed server with plain Docker |
| `.github/workflows/aiagent-deploy.yml` | Volume creation, missing-login warning, runner start |
| `aiteam/aiagent/src/AiAgent/Runner/RunnerPolicy.cs` | CLI arguments, secret removal, workspace checks, output parsing |
| `aiteam/aiagent/src/AiAgent/Runner/RunnerServer.cs` | Starts the CLI for each job, job limit |
