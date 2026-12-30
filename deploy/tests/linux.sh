#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
image="ctx-ui-systemd-test"
box="ctx-ui-install-test"
dist="$(mktemp -d)"
failures=0

case "$(uname -m)" in
    x86_64 | amd64) arch=x64 ;;
    aarch64 | arm64) arch=arm64 ;;
    *) echo "unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac

cleanup() {
    docker rm -f "$box" > /dev/null 2>&1 || true
    rm -rf "$dist"
}
trap cleanup EXIT

in_box() {
    docker exec "$box" "$@"
}

check() {
    local name="$1"
    shift
    if "$@"; then
        echo "ok    $name"
    else
        echo "FAIL  $name"
        failures=$((failures + 1))
    fi
}

equals() {
    [ "$1" = "$2" ] || { echo "      expected: $1"; echo "      actual:   $2"; return 1; }
}

contains() {
    [[ "$2" == *"$1"* ]] || { echo "      expected to contain: $1"; echo "      actual: $2"; return 1; }
}

status() {
    in_box curl -s -o /dev/null -w '%{http_code}' "$@" http://127.0.0.1:8080/mcp/smoke
}

panel_status() {
    in_box curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:8080$1"
}

status_becomes() {
    local expected="$1" actual=""
    shift
    for _ in $(seq 1 20); do
        actual="$(status "$@")"
        if [ "$actual" = "$expected" ]; then
            return 0
        fi
        sleep 0.5
    done
    echo "      expected: $expected"
    echo "      actual:   $actual"
    return 1
}

"$root/deploy/package.sh" 0.0.1 "$dist" > /dev/null
first="ctx-ui-0.0.1-linux-$arch.tar.gz"
second="ctx-ui-0.0.2-linux-$arch.tar.gz"
mkdir "$dist/next"
tar -xzf "$dist/$first" -C "$dist/next"
echo 0.0.2 > "$dist/next/ctx-ui/VERSION"
tar -C "$dist/next" -czf "$dist/$second" ctx-ui
mkdir "$dist/v0.0.2"
cp "$dist/$second" "$dist/v0.0.2/"
sed 's/^default_version=.*/default_version="0.0.2"/' "$root/deploy/linux/install.sh" > "$dist/v0.0.2/install.sh"
(cd "$dist/v0.0.2" && sha256sum "$second" install.sh > SHA256SUMS)
third="ctx-ui-0.0.3-linux-$arch.tar.gz"
echo 0.0.3 > "$dist/next/ctx-ui/VERSION"
tar -C "$dist/next" -czf "$dist/$third" ctx-ui
mkdir -p "$dist/v0.0.3" "$dist/bin"
mv "$dist/$third" "$dist/v0.0.3/"
(cd "$dist/v0.0.3" && sha256sum "$third" > SHA256SUMS)
cat > "$dist/bin/curl" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail

case "${!#}" in
    https://github.com/Echways/ctx-ui/releases/latest)
        printf '%s' 'https://github.com/Echways/ctx-ui/releases/tag/v0.0.3'
        ;;
    https://github.com/Echways/ctx-ui/releases/download/v0.0.3/*)
        url="${!#}"
        exec /usr/bin/curl "${@:1:$#-1}" "file:///dist/v0.0.3/${url##*/}"
        ;;
    *)
        exec /usr/bin/curl "$@"
        ;;
esac
EOF
chmod +x "$dist/bin/curl"
rm "$dist/next/ctx-ui/ctx-ui.sh"
tar -C "$dist/next" -czf "$dist/broken.tar.gz" ctx-ui
cp "$root/deploy/linux/install.sh" "$dist/install-unstamped.sh"
mkdir "$dist/tampered"
cp "$dist/SHA256SUMS" "$dist/$first" "$dist/tampered/"
echo tampered >> "$dist/tampered/$first"
dotnet publish "$root/tests/fixtures/SampleExtension" -c Release -o "$dist/extension/sample" > /dev/null
chmod -R a+rX "$dist"

docker build -q -t "$image" -f "$root/deploy/tests/systemd.Dockerfile" "$root/deploy/tests" > /dev/null
docker rm -f "$box" > /dev/null 2>&1 || true
docker run -d --name "$box" --privileged --cgroupns private \
    --tmpfs /run --tmpfs /run/lock --tmpfs /tmp -v "$dist:/dist:ro" "$image" > /dev/null
for _ in $(seq 1 30); do
    state="$(in_box systemctl is-system-running 2> /dev/null || true)"
    if [ "$state" = running ] || [ "$state" = degraded ]; then
        break
    fi
    sleep 1
done

echo "== refusals"
output="$(in_box bash /dist/install-unstamped.sh 2>&1)" && code=0 || code=$?
check "unstamped installer needs a version" equals 1 "$code"
check "unstamped installer explains" contains "no version given" "$output"
output="$(in_box bash /dist/install.sh --purge 2>&1)" && code=0 || code=$?
check "purge alone is refused" equals 1 "$code"
output="$(in_box bash /dist/install.sh --archive /dist/SHA256SUMS 2>&1)" && code=0 || code=$?
check "foreign archive is refused" equals 1 "$code"
output="$(in_box env CTX_UI_DOWNLOAD_URL=file:///dist/tampered bash /dist/install.sh 2>&1)" && code=0 || code=$?
check "tampered download is refused" equals 1 "$code"
check "tampered download explains" contains "checksum" "$output"
output="$(in_box bash /dist/install.sh --archive "/dist/$first" --listen "http://127.0.0.1:8080; reboot" 2>&1)" && code=0 || code=$?
check "address with shell syntax is refused" equals 1 "$code"
check "refused address leaves no settings" equals "" "$(in_box sh -c 'ls /etc/ctx-ui/ctx-ui.env 2>/dev/null' || true)"
check "nothing is installed after refusals" equals "" "$(in_box sh -c 'ls -d /opt/ctx-ui 2>/dev/null' || true)"

echo "== install"
output="$(in_box env CTX_UI_DOWNLOAD_URL=file:///dist bash /dist/install.sh \
    --public-url https://mcp.example.com/ --listen http://127.0.0.1:8080 2>&1)" || true
check "installer reports the version" contains "ctx-ui 0.0.1 is installed and running." "$output"
check "service is active" equals active "$(in_box systemctl is-active ctx-ui)"
check "service is enabled" equals enabled "$(in_box systemctl is-enabled ctx-ui)"
check "service runs as ctx-ui" equals ctx-ui "$(in_box ps -o user= -C ctx-ui | sort -u)"
check "program directory" equals "755 root:root" "$(in_box stat -c '%a %U:%G' /opt/ctx-ui)"
check "settings file" equals "640 root:ctx-ui" "$(in_box stat -c '%a %U:%G' /etc/ctx-ui/ctx-ui.env)"
check "data directory" equals "700 ctx-ui:ctx-ui" "$(in_box stat -c '%a %U:%G' /var/lib/ctx-ui)"
check "settings content" equals \
    "Urls=http://127.0.0.1:8080 CtxUi__PublicUrl=https://mcp.example.com CtxUi__DataDir=/var/lib/ctx-ui" \
    "$(in_box cat /etc/ctx-ui/ctx-ui.env | tr '\n' ' ' | sed 's/ $//')"

echo "== command line"
output="$(in_box sh -c 'cd / && ctx-ui inbound add smoke --url http://127.0.0.1:9/mcp' 2>&1)" || true
check "inbound address starts with the public url" contains "https://mcp.example.com/mcp/smoke" "$output"
output="$(in_box sh -c 'cd / && ctx-ui client add smoke --inbound smoke' 2>&1)" || true
token="$(echo "$output" | grep -o -E 'tnk_[A-Za-z0-9]{32}' | head -n 1 || true)"
check "client add prints a token" [ -n "$token" ]
check "data files belong to ctx-ui" equals "" "$(in_box find /var/lib/ctx-ui ! -user ctx-ui)"
check "request without a token is rejected" status_becomes 401
check "request with the token reaches forwarding" status_becomes 502 -H "Authorization: Bearer $token"
output="$(in_box runuser -u nobody -- ctx-ui inbound list 2>&1)" && code=0 || code=$?
check "other users are refused" equals 1 "$code"
check "refusal mentions sudo" contains "sudo" "$output"

echo "== panel"
output="$(in_box sh -c 'cd / && ctx-ui admin add root' 2>&1)" || true
panel="$(echo "$output" | grep -o -E 'https://mcp\.example\.com/[a-z0-9]{16}/' | head -n 1 || true)"
check "admin add prints the panel address" [ -n "$panel" ]
check "admin add prints a password" contains "Password:  " "$output"
path="${panel#https://mcp.example.com}"
check "login form is served under the secret path" equals 200 "$(panel_status "${path}login")"
check "panel styles are in the archive" equals 200 "$(panel_status "${path}_content/MudBlazor/MudBlazor.min.css")"
check "panel script is in the archive" equals 200 "$(panel_status "${path}_framework/blazor.web.js")"
check "swagger ui is in the archive" equals 200 "$(panel_status "${path}swagger/index.html")"
check "api asks for a key" equals 401 "$(panel_status "${path}api/v1/inbounds")"
check "panel does not exist without the secret path" equals 404 "$(panel_status /login)"

echo "== extensions"
output="$(in_box sh -c 'cd / && ctx-ui extension install /dist/extension/sample-1.2.3.zip' 2>&1)" || true
check "extension install reminds about the restart" contains "restart ctx-ui" "$output"
in_box systemctl restart ctx-ui
check "service is active with the extension" equals active "$(in_box systemctl is-active ctx-ui)"
check "extension is listed as working" contains "sample  1.2.3  ok" "$(in_box sh -c 'cd / && ctx-ui extension list' 2>&1)"
healthy() {
    for _ in $(seq 1 20); do
        if in_box /opt/ctx-ui/ctx-ui health > /dev/null 2>&1; then
            return 0
        fi
        sleep 0.5
    done
    return 1
}
check "health is fine with the extension" healthy
check "extension files belong to ctx-ui" equals "" "$(in_box find /var/lib/ctx-ui/extensions /var/lib/ctx-ui/extension-data ! -user ctx-ui)"
check "extension styles are served" equals 200 "$(panel_status "${path}_content/SampleExtension/sample.css")"
output="$(in_box sh -c 'cd / && ctx-ui extension remove sample --purge' 2>&1)" || true
check "extension remove reminds about the restart" contains "restart ctx-ui" "$output"
in_box systemctl restart ctx-ui
check "health is fine after removal" healthy

echo "== down and up"
output="$(in_box runuser -u ctx-ui -- ctx-ui down 2>&1)" && code=0 || code=$?
check "down without root is refused" equals "1 active" "$code $(in_box systemctl is-active ctx-ui)"
output="$(in_box ctx-ui down 2>&1)" || true
check "down says how to start again" contains "sudo ctx-ui up" "$output"
check "down stops the service" equals inactive "$(in_box systemctl is-active ctx-ui || true)"
check "down stops update activation" equals inactive "$(in_box systemctl is-active ctx-ui-update.socket || true)"
check "down keeps it off at boot" equals disabled "$(in_box systemctl is-enabled ctx-ui || true)"
check "panel is unreachable after down" equals 000 "$(panel_status "${path}login" || true)"
output="$(in_box ctx-ui up 2>&1)" || true
check "up reports running" contains "ctx-ui is running." "$output"
check "up starts the service" equals active "$(in_box systemctl is-active ctx-ui)"
check "up restores update activation" equals active "$(in_box systemctl is-active ctx-ui-update.socket)"
check "up brings back start at boot" equals enabled "$(in_box systemctl is-enabled ctx-ui)"
check "client works after up" status_becomes 502 -H "Authorization: Bearer $token"

echo "== update"
check "version command" equals 0.0.1 "$(in_box ctx-ui version)"
pid="$(in_box systemctl show -p MainPID --value ctx-ui)"
output="$(in_box sh -c 'cd / && CTX_UI_DOWNLOAD_URL=file:///dist ctx-ui update' 2>&1)" || true
check "update to the installed version says so" contains "ctx-ui 0.0.1 is already installed" "$output"
check "update to the installed version keeps the service" equals "$pid" "$(in_box systemctl show -p MainPID --value ctx-ui)"
output="$(in_box runuser -u ctx-ui -- ctx-ui update 2>&1)" && code=0 || code=$?
check "update without root is refused" equals 1 "$code"
output="$(in_box sh -c 'cd / && CTX_UI_DOWNLOAD_URL=file:///dist/missing ctx-ui update' 2>&1)" && code=0 || code=$?
check "update without a reachable release fails" equals "1 active" "$code $(in_box systemctl is-active ctx-ui)"
output="$(in_box sh -c 'cd / && CTX_UI_DOWNLOAD_URL=file:///dist/v0.0.2 ctx-ui update 0.0.2' 2>&1)" || true
check "update reports the upgrade" contains "ctx-ui updated from 0.0.1 to 0.0.2" "$output"
check "settings are untouched" contains "CtxUi__PublicUrl=https://mcp.example.com" "$(in_box cat /etc/ctx-ui/ctx-ui.env)"
check "new version is in place" equals 0.0.2 "$(in_box ctx-ui version)"
check "no installer is left behind" equals "" "$(in_box find /tmp -maxdepth 1 -name 'tmp.*' -type f)"
check "service is active after upgrade" equals active "$(in_box systemctl is-active ctx-ui)"
check "client survives the upgrade" status_becomes 502 -H "Authorization: Bearer $token"
check "panel address survives the upgrade" contains "$panel" "$(in_box sh -c 'cd / && ctx-ui admin path' 2>&1)"
check "login form is served after the upgrade" equals 200 "$(panel_status "${path}login")"

echo "== panel update"
check "the installer enables the update socket" equals active "$(in_box systemctl is-active ctx-ui-update.socket || true)"
check "the running service owns the update socket" equals ctx-ui "$(in_box stat -c %U /run/ctx-ui-update.sock || true)"
in_box mkdir -p /etc/systemd/system/ctx-ui-update@.service.d
in_box sh -c 'printf "%s\n" "[Service]" "Environment=PATH=/dist/bin:/usr/bin:/usr/sbin" > /etc/systemd/system/ctx-ui-update@.service.d/test.conf'
in_box systemctl daemon-reload
in_box runuser -u ctx-ui -- curl --silent --max-time 1 --unix-socket /run/ctx-ui-update.sock http://localhost/ || true
panel_update_finishes() {
    for _ in $(seq 1 50); do
        if [ "$(in_box ctx-ui version)" = 0.0.3 ] &&
            in_box systemctl is-active --quiet ctx-ui &&
            in_box curl -fs http://127.0.0.1:8080/healthz > /dev/null &&
            [ -z "$(in_box systemctl list-units --state=activating --no-legend 'ctx-ui-update@*.service')" ]; then
            return 0
        fi
        sleep 0.5
    done
    in_box journalctl -u 'ctx-ui-update@*' -n 30 --no-pager
    return 1
}
check "the panel request installs the newer release through the socket" panel_update_finishes
check "the client survives a panel upgrade" status_becomes 502 -H "Authorization: Bearer $token"
check "the panel address survives a panel upgrade" contains "$panel" "$(in_box ctx-ui admin path)"
in_box rm /etc/systemd/system/ctx-ui-update@.service.d/test.conf
in_box systemctl daemon-reload

echo "== reinstall"
output="$(in_box bash /dist/install.sh --archive "/dist/v0.0.3/$third" --public-url https://other.example.com 2>&1)" || true
check "archive is installed over the same version" contains "ctx-ui 0.0.3 is installed and running." "$output"
check "installer says settings were kept" contains "new values were not applied" "$output"
check "settings stay untouched" contains "CtxUi__PublicUrl=https://mcp.example.com" "$(in_box cat /etc/ctx-ui/ctx-ui.env)"

output="$(in_box bash /dist/install.sh --archive /dist/SHA256SUMS 2>&1)" && code=0 || code=$?
check "refused archive leaves the service running" equals "1 active" "$code $(in_box systemctl is-active ctx-ui)"

output="$(in_box bash /dist/install.sh --archive /dist/broken.tar.gz 2>&1)" && code=0 || code=$?
check "failed installation restores the previous release" contains "previous release was restored" "$output"
check "rollback leaves the previous version running" equals "1 0.0.3 active" "$code $(in_box ctx-ui version) $(in_box systemctl is-active ctx-ui)"

echo "== uninstall"
in_box bash /dist/install.sh --uninstall > /dev/null 2>&1 || true
check "program is removed" equals "" "$(in_box sh -c 'ls -d /opt/ctx-ui /usr/local/bin/ctx-ui /etc/systemd/system/ctx-ui.service 2>/dev/null' || true)"
check "the update socket is removed" equals "" "$(in_box systemctl list-unit-files ctx-ui-update.socket --no-legend || true)"
check "data and settings stay" equals "/etc/ctx-ui/ctx-ui.env /var/lib/ctx-ui/ctx-ui.db" \
    "$(in_box sh -c 'ls /etc/ctx-ui/ctx-ui.env /var/lib/ctx-ui/ctx-ui.db' | tr '\n' ' ' | sed 's/ $//')"
in_box bash /dist/install.sh --uninstall --purge > /dev/null 2>&1 || true
check "purge removes data and settings" equals "" "$(in_box sh -c 'ls -d /etc/ctx-ui /var/lib/ctx-ui 2>/dev/null' || true)"
check "purge removes the user" equals "" "$(in_box sh -c 'getent passwd ctx-ui' || true)"

echo "== ctx-ui uninstall"
in_box bash /dist/install.sh --archive "/dist/$second" > /dev/null 2>&1 || true
in_box sh -c 'cd / && ctx-ui admin add root' > /dev/null 2>&1 || true
output="$(in_box ctx-ui uninstall 2>&1)" && code=0 || code=$?
check "uninstall without a terminal is refused" equals "1 active" "$code $(in_box systemctl is-active ctx-ui)"
check "refusal mentions --yes" contains "--yes" "$output"
output="$(in_box runuser -u ctx-ui -- ctx-ui uninstall --yes 2>&1)" && code=0 || code=$?
check "uninstall without root is refused" equals "1 active" "$code $(in_box systemctl is-active ctx-ui)"
output="$(in_box ctx-ui uninstall --force 2>&1)" && code=0 || code=$?
check "unknown uninstall option is refused" equals "1 active" "$code $(in_box systemctl is-active ctx-ui)"
output="$(in_box ctx-ui uninstall --keep-data --yes 2>&1)" || true
check "uninstall --keep-data says what was kept" contains "were kept" "$output"
check "uninstall --keep-data removes the program" equals "" "$(in_box sh -c 'ls -d /opt/ctx-ui /usr/local/bin/ctx-ui /etc/systemd/system/ctx-ui.service 2>/dev/null' || true)"
check "uninstall --keep-data keeps data and settings" equals "/etc/ctx-ui/ctx-ui.env /var/lib/ctx-ui/ctx-ui.db" \
    "$(in_box sh -c 'ls /etc/ctx-ui/ctx-ui.env /var/lib/ctx-ui/ctx-ui.db' | tr '\n' ' ' | sed 's/ $//')"
in_box bash /dist/install.sh --archive "/dist/$second" > /dev/null 2>&1 || true
check "reinstall finds the kept administrator" contains "root" "$(in_box sh -c 'cd / && ctx-ui admin list' 2>&1)"
output="$(in_box ctx-ui uninstall --yes 2>&1)" || true
check "uninstall reports full removal" contains "removed together with settings and data" "$output"
check "uninstall stops the service" equals "" "$(in_box sh -c 'pgrep -u ctx-ui' || true)"
check "uninstall removes the unit" equals "" "$(in_box sh -c 'systemctl list-unit-files ctx-ui.service --no-legend' || true)"
check "uninstall removes everything" equals "" \
    "$(in_box sh -c 'ls -d /opt/ctx-ui /usr/local/bin/ctx-ui /etc/systemd/system/ctx-ui.service /etc/ctx-ui /var/lib/ctx-ui 2>/dev/null' || true)"
check "uninstall removes the user" equals "" "$(in_box sh -c 'getent passwd ctx-ui' || true)"
check "uninstall removes the group" equals "" "$(in_box sh -c 'getent group ctx-ui' || true)"

echo "== pre-existing account"
in_box useradd --system --user-group --no-create-home ctx-ui
uid_before="$(in_box id -u ctx-ui)"
in_box bash /dist/install.sh --archive "/dist/$second"
in_box bash /dist/install.sh --uninstall --purge
check "purge preserves a pre-existing user" equals "$uid_before" "$(in_box id -u ctx-ui)"

if [ "$failures" -ne 0 ]; then
    echo "$failures check(s) failed"
    exit 1
fi
echo "all checks passed"
