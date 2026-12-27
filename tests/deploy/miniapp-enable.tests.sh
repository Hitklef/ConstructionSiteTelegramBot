#!/usr/bin/env bash
# shellcheck disable=SC2016 # every check is a string that check() evaluates, which is where its variables are used
# deploy/miniapp-enable.sh against a fake docker, ufw, resolver and curl (runbook §6): the first run that prepares a
# server whose A record is not there yet, the run that finds the record and makes Caddy fetch the certificate now,
# the run that finds everything done, and the arguments it refuses. The real thing only ever runs on the server.
# Nothing runs it by itself. Run it after changing miniapp-enable.sh, on any Linux machine with bash and coreutils:
# bash tests/deploy/miniapp-enable.tests.sh
set -euo pipefail

repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT

export FAKE_STATE=$root/state TMPDIR=$root/tmp PATH="$root/bin:$PATH"
export IBK_STACK_DIR=$root/opt/ibk-bots IBK_DEPLOY_READY_SECONDS=3 IBK_MINIAPP_CERT_SECONDS=1
mkdir -p "$FAKE_STATE" "$TMPDIR" "$root/bin" "$IBK_STACK_DIR"

# --- the fakes: each records its calls; the resolver and the public address answer what a check set up ------------
cat > "$root/bin/docker" << 'FAKE'
#!/usr/bin/env bash
set -euo pipefail
s=$FAKE_STATE
echo "docker $* (in $(basename "$PWD"))" >> "$s/calls.log"
[ "$1" = compose ] || { echo "fake docker: unexpected $*" >&2; exit 2; }
shift
args=" $* "
case "$args" in
  *" config -q "*) grep -q '^COMPOSE_PROFILES=web$' .env || { echo "config without the web profile" >&2; exit 1; } ;;
  *" up -d "*) echo up >> "$s/stack" ;;
  *" exec -T app curl "*) [ -e "$s/stack" ] ;;
  *" restart caddy "*) echo restarted >> "$s/caddy" ;;
  *" logs "*) echo "the app's last lines" ;;
  *) echo "fake docker compose: unexpected $*" >&2; exit 2 ;;
esac
FAKE
cat > "$root/bin/ufw" << 'FAKE'
#!/usr/bin/env bash
echo "ufw $*" >> "$FAKE_STATE/calls.log"
[ "$1" = status ] && echo "Status: active"
exit 0
FAKE
cat > "$root/bin/getent" << 'FAKE'
#!/usr/bin/env bash
# ahostsv4 <name>: the addresses in $FAKE_STATE/dns, or nothing (exit 2) when the record is not there.
[ -s "$FAKE_STATE/dns" ] || exit 2
while read -r address; do printf '%s STREAM %s\n' "$address" "$2"; done < "$FAKE_STATE/dns"
FAKE
cat > "$root/bin/hostname" << 'FAKE'
#!/usr/bin/env bash
echo "203.0.113.10 10.0.0.2"
FAKE
cat > "$root/bin/curl" << 'FAKE'
#!/usr/bin/env bash
# The public address: the code in $FAKE_STATE/https, or no answer at all (code 000, exit 7) when there is none.
echo "curl $*" >> "$FAKE_STATE/calls.log"
if [ -s "$FAKE_STATE/https" ]; then cat "$FAKE_STATE/https"; else printf '000'; exit 7; fi
FAKE
chmod +x "$root/bin"/*

# --- the stack as runbook §3 left it ------------------------------------------------------------------------------
stack=$IBK_STACK_DIR
printf 'POSTGRES_PASSWORD=pg-secret\nDOMAIN=\nACME_EMAIL=\nMiniApp__BaseUrl=\nIBK_IMAGE=ghcr.io/x:1\n' > "$stack/.env"
chmod 600 "$stack/.env"
echo "services: {}" > "$stack/docker-compose.yml"

failures=0
check() {
  if eval "$2"; then echo "ok - $1"; else echo "not ok - $1"; failures=$((failures + 1)); fi
}
run() { # arguments… → exit status, output in $root/out. Through bash: the checkout keeps no executable bit (runbook §6 runs it the same way).
  local status=0
  bash "$repo/deploy/miniapp-enable.sh" "$@" > "$root/out" 2>&1 || status=$?
  return "$status"
}
env_of() { grep -E "^$1=" "$stack/.env" | tail -n 1 | cut -d= -f2-; }
count() { grep -cE "^$1=" "$stack/.env" || true; }

echo "# what is refused"
check "no stack is an error" 'IBK_STACK_DIR=$root/nowhere run bot.example.com a@b.c; [ $? -ne 0 ] && grep -q "holds no .env" "$root/out"'
check "one argument is a usage error" '! run bot.example.com && grep -q "^usage:" "$root/out"'
check "a URL is not a host name" '! run https://bot.example.com a@b.c && grep -q "is not a host name" "$root/out"'
check "a bare word is not a host name" '! run bot a@b.c'
check "a word is not an e-mail" '! run bot.example.com admin && grep -q "is not an e-mail" "$root/out"'
check "no arguments before the first run: DOMAIN is empty" '! run && grep -q "DOMAIN is empty" "$root/out"'
check "nothing was written or started by any of those" '[ -z "$(env_of DOMAIN)" ] && [ ! -e "$FAKE_STATE/stack" ] && [ ! -e "$FAKE_STATE/calls.log" ]'

echo "# the first run, before the A record exists"
check "exits 0" 'run Bot.Example.com admin@example.com'
check "DOMAIN, lower-cased" '[ "$(env_of DOMAIN)" = bot.example.com ]'
check "ACME_EMAIL" '[ "$(env_of ACME_EMAIL)" = admin@example.com ]'
check "MiniApp__BaseUrl is https" '[ "$(env_of MiniApp__BaseUrl)" = https://bot.example.com ]'
check "COMPOSE_PROFILES=web, so every update keeps Caddy" '[ "$(env_of COMPOSE_PROFILES)" = web ]'
check "each key once, the empty lines replaced" '[ "$(count DOMAIN)" = 1 ] && [ "$(count ACME_EMAIL)" = 1 ] && [ "$(count MiniApp__BaseUrl)" = 1 ] && [ "$(count COMPOSE_PROFILES)" = 1 ]'
check "the rest of .env is kept" 'grep -qx "POSTGRES_PASSWORD=pg-secret" "$stack/.env" && grep -qx "IBK_IMAGE=ghcr.io/x:1" "$stack/.env"'
check ".env keeps its mode" '[ "$(stat -c %a "$stack/.env")" = 600 ]'
if [ "$(id -u)" -eq 0 ]; then
  check "ufw opened 80 and 443" 'grep -qx "ufw allow 80,443/tcp" "$FAKE_STATE/calls.log"'
else
  check "not root: ufw untouched and said so" '! grep -q "ufw allow" "$FAKE_STATE/calls.log" && grep -q "not root: ufw was not touched" "$root/out"'
fi
check "compose was checked, then brought up, in the stack directory" 'grep -q "docker compose config -q (in ibk-bots)" "$FAKE_STATE/calls.log" && grep -q "docker compose up -d (in ibk-bots)" "$FAKE_STATE/calls.log"'
check "the app answered /readyz" 'grep -q "the app answers /readyz" "$root/out"'
check "the record is reported missing" 'grep -q "does not resolve yet" "$root/out"'
check "HTTPS is reported as expected to fail, Caddy not restarted" 'grep -q "expected until the A record points here" "$root/out" && [ ! -e "$FAKE_STATE/caddy" ]'

echo "# the run after the A record appeared, no arguments"
echo "203.0.113.10" > "$FAKE_STATE/dns"
: > "$FAKE_STATE/calls.log"
check "exits 0" 'run'
check ".env unchanged" 'grep -q ".env already says so" "$root/out" && [ "$(env_of DOMAIN)" = bot.example.com ] && [ "$(count DOMAIN)" = 1 ]'
check "the record resolves here" 'grep -q "(this server)" "$root/out"'
check "Caddy was restarted to fetch the certificate now" 'grep -qx restarted "$FAKE_STATE/caddy" && grep -q "restarting Caddy" "$root/out"'
check "…and HTTPS still waiting is said so" 'grep -q "give it a minute and run this script again" "$root/out"'

echo "# the run that finds it all done"
printf '401' > "$FAKE_STATE/https"
rm -f "$FAKE_STATE/caddy"
check "exits 0" 'run bot.example.com admin@example.com'
check "401 is the published Mini App" 'grep -q "401 — the Mini App is published" "$root/out"'
check "Caddy left alone" '[ ! -e "$FAKE_STATE/caddy" ]'

echo "# the record that points elsewhere"
echo "203.0.113.9" > "$FAKE_STATE/dns"
: > "$FAKE_STATE/https"
check "exits 0 and says where it points" 'run && grep -q "the A record points elsewhere" "$root/out" && [ ! -e "$FAKE_STATE/caddy" ]'

echo "# a stack that does not come up"
rm -f "$FAKE_STATE/stack"
cat > "$root/bin/docker" << 'FAKE'
#!/usr/bin/env bash
case " $* " in *" exec -T app curl "*) exit 1 ;; *" logs "*) echo "the app's last lines" ;; *) exit 0 ;; esac
FAKE
check "an app that never answers /readyz fails with its log" '! run && grep -q "did not answer /readyz" "$root/out" && grep -q "the app'"'"'s last lines" "$root/out"'

echo
if [ "$failures" -gt 0 ]; then
  echo "$failures check(s) failed; the last output:"
  cat "$root/out"
  exit 1
fi
echo "all miniapp-enable.sh checks passed"
