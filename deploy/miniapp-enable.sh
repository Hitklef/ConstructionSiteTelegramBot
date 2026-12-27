#!/usr/bin/env bash
# IBK bots — publishes the Mini App at a domain (runbook §6, plan/20 §4, plan/21 §3).
#
# The owner runs it once on the server, as root, from the repository clone beside the stack (through bash: the
# clone's files are not executable):
#   bash /opt/ibk-bots/src/deploy/miniapp-enable.sh bot.example.com admin@example.com
# and may run it again at any time, with or without the arguments (without them it reads the domain and the
# e-mail back from .env): every step is idempotent, and a second run reports where things stand.
#
# What one run does, in order:
#   1. opens ports 80 and 443 in ufw when ufw is active (Caddy needs both: 80 for the certificate, 443 for the app);
#   2. writes DOMAIN, ACME_EMAIL, MiniApp__BaseUrl=https://<domain> and COMPOSE_PROFILES=web into the stack's .env —
#      the last one is what keeps Caddy in the stack: every update runs plain `docker compose up -d`, and compose reads
#      COMPOSE_PROFILES from .env, so Caddy survives every update instead of ending with the next one;
#   3. `docker compose up -d` — Caddy starts, and the app restarts with its base URL (a few seconds, like a deploy);
#   4. waits for the app to answer /readyz, then says whether the domain resolves to this server and whether
#      https://<domain>/app answers 401 (the right answer: pages open from Telegram only).
#
# The DNS record may come later than this run: Caddy keeps asking for the certificate at growing intervals (minutes
# at first, up to six hours), so once the record exists the app is reachable within hours with nobody touching the
# server — or at once, after running this script again: when the domain resolves here and HTTPS still does not
# answer, it restarts Caddy, which retries immediately.
set -euo pipefail
umask 077

readonly STACK_DIR="${IBK_STACK_DIR:-/opt/ibk-bots}"
readonly READY_SECONDS="${IBK_DEPLOY_READY_SECONDS:-90}"
readonly CERT_SECONDS="${IBK_MINIAPP_CERT_SECONDS:-60}"

log() { printf '[miniapp %s] %s\n' "$(date -u +%H:%M:%S)" "$*" >&2; }
fail() { log "ERROR: $*"; exit 1; }

usage() {
  cat >&2 << 'USAGE'
usage: miniapp-enable.sh [<domain> <acme e-mail>]
  <domain>       the host the Mini App is published at, e.g. bot.example.com (an A record of it must point at this server)
  <acme e-mail>  where Let's Encrypt writes about an expiring certificate
Without arguments, the domain and the e-mail already in .env are used.
USAGE
  exit 2
}

# The value of the last KEY= line of an env file, or nothing. The file is never sourced: its values hold ';'.
env_get() {
  { grep -E "^$2=" "$1" || true; } | tail -n 1 | cut -d= -f2- | tr -d '\r'
}

# Replaces every KEY= line with one, atomically (a half-written .env would lose the secrets), keeping the file's mode
# and owner — this script runs as root, and the user the stack belongs to could not read a root-owned .env.
env_set() {
  local file=$1 key=$2 value=$3 next
  next=$(mktemp "$file.XXXXXX")
  { grep -vE "^$key=" "$file" || true; printf '%s=%s\n' "$key" "$value"; } > "$next"
  chmod --reference="$file" "$next"
  chown --reference="$file" "$next"
  mv -f "$next" "$file"
}

compose() {
  (cd "$STACK_DIR" && docker compose "$@")
}

# ----- the arguments --------------------------------------------------------------------------------------------
if [ ! -f "$STACK_DIR/.env" ] || [ ! -f "$STACK_DIR/docker-compose.yml" ]; then
  fail "$STACK_DIR holds no .env and docker-compose.yml (IBK_STACK_DIR points the script at another stack)"
fi

case $# in
  0)
    domain=$(env_get "$STACK_DIR/.env" DOMAIN)
    email=$(env_get "$STACK_DIR/.env" ACME_EMAIL)
    [ -n "$domain" ] || { log "DOMAIN is empty in $STACK_DIR/.env: the first run needs the domain and the e-mail"; usage; }
    ;;
  2) domain=$1 email=$2 ;;
  *) usage ;;
esac
domain=${domain,,}
[[ $domain =~ ^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$ ]] ||
  fail "'$domain' is not a host name (letters, digits and hyphens, at least one dot, no scheme and no path)"
[[ $email =~ ^[^@[:space:]]+@[^@[:space:]]+\.[^@[:space:]]+$ ]] || fail "'$email' is not an e-mail address"
readonly domain email
readonly base_url="https://$domain"

# ----- 1. the firewall ------------------------------------------------------------------------------------------
if command -v ufw > /dev/null 2>&1 && [ "$(id -u)" -eq 0 ] && ufw status 2> /dev/null | grep -q '^Status: active'; then
  ufw allow 80,443/tcp > /dev/null
  log "ufw: 80 and 443 open"
elif command -v ufw > /dev/null 2>&1 && [ "$(id -u)" -ne 0 ]; then
  log "not root: ufw was not touched — make sure 80 and 443 are open (sudo ufw allow 80,443/tcp)"
else
  log "no active ufw: nothing to open here (make sure 80 and 443 reach this server)"
fi

# ----- 2. the stack's .env ----------------------------------------------------------------------------------------
changed=0
for pair in "DOMAIN=$domain" "ACME_EMAIL=$email" "MiniApp__BaseUrl=$base_url" "COMPOSE_PROFILES=web"; do
  key=${pair%%=*} value=${pair#*=}
  if [ "$(env_get "$STACK_DIR/.env" "$key")" != "$value" ]; then
    env_set "$STACK_DIR/.env" "$key" "$value"
    changed=1
  fi
done
if ((changed)); then
  log ".env: DOMAIN=$domain ACME_EMAIL=$email MiniApp__BaseUrl=$base_url COMPOSE_PROFILES=web"
else
  log ".env already says so"
fi

compose config -q || fail "docker compose rejects the stack with this .env; nothing was started"

# ----- 3. the stack -----------------------------------------------------------------------------------------------
# With COMPOSE_PROFILES=web in .env the plain `up -d` includes Caddy — the same command every update ends with.
compose up -d
log "stack up: Caddy is in it, the app has its base URL"

# ----- 4. where things stand ---------------------------------------------------------------------------------------
deadline=$((SECONDS + READY_SECONDS))
until compose exec -T app curl -fsS http://127.0.0.1:8080/readyz > /dev/null 2>&1; do
  ((SECONDS < deadline)) || fail "the app did not answer /readyz within ${READY_SECONDS} s; its last lines: $(compose logs --no-color --tail=30 app 2>&1 | tail -n 30)"
  sleep 2
done
log "the app answers /readyz"

# Does the domain resolve to this server? `getent` asks the resolver the way everything else does.
mapfile -t resolved < <(getent ahostsv4 "$domain" 2> /dev/null | awk '{print $1}' | sort -u || true)
mapfile -t mine < <(hostname -I 2> /dev/null | tr ' ' '\n' | grep -E '^[0-9]+(\.[0-9]+){3}$' | sort -u || true)
dns=unknown
if ((${#resolved[@]} == 0)); then
  dns=missing
else
  dns=elsewhere
  for address in "${resolved[@]}"; do
    for own in "${mine[@]}"; do
      [ "$address" = "$own" ] && dns=here
    done
  done
fi

# What the public address answers; "000" is no answer at all (no DNS, no route, or no certificate yet).
https_code() {
  local code
  code=$(curl -sS -o /dev/null -w '%{http_code}' --max-time 15 "$base_url/app" 2> /dev/null) || true
  printf '%s' "${code:-000}"
}
code=$(https_code)
if [ "$dns" = here ] && [ "$code" = 000 ]; then
  # The record exists but Caddy is between two attempts at the certificate: a restart makes it try now.
  log "$domain resolves here and HTTPS does not answer yet: restarting Caddy so it asks for the certificate now"
  compose restart caddy > /dev/null 2>&1 || true
  deadline=$((SECONDS + CERT_SECONDS))
  while [ "$code" = 000 ] && ((SECONDS < deadline)); do
    sleep 5
    code=$(https_code)
  done
fi

printf '\n'
case $dns in
  here) printf 'DNS:    %s -> %s (this server)\n' "$domain" "${resolved[*]}" ;;
  elsewhere) printf 'DNS:    %s -> %s, but this server is %s: the A record points elsewhere\n' "$domain" "${resolved[*]}" "${mine[*]:-?}" ;;
  missing) printf 'DNS:    %s does not resolve yet: the A record is not there, or has not propagated\n' "$domain" ;;
esac
case $code in
  401) printf 'HTTPS:  %s/app -> 401 — the Mini App is published; pages open from Telegram only, as they should\n' "$base_url" ;;
  000) printf 'HTTPS:  %s/app does not answer yet' "$base_url"
       if [ "$dns" = here ]; then
         printf ' — Caddy is asking for the certificate; give it a minute and run this script again\n'
       else
         printf ' — expected until the A record points here; Caddy keeps trying, and this script can be run again then\n'
       fi ;;
  *) printf 'HTTPS:  %s/app -> %s (expected 401; see "docker compose logs caddy" in %s)\n' "$base_url" "$code" "$STACK_DIR" ;;
esac
printf 'Chat:   the 📊 menu button and the report buttons are built from %s from now on\n' "$base_url"
