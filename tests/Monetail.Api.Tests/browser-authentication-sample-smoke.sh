#!/usr/bin/env bash
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
sample="$root/samples/Authentication.Browser/bin/Release/net11.0/Monetail.Authentication.BrowserSample.dll"
origin=https://localhost:7443
if [[ $# -gt 1 || ($# -eq 1 && $1 != --browser) ]]; then
    printf 'Usage: %s [--browser]\n' "$0" >&2
    exit 2
fi
if [[ ! -f "$sample" ]]; then
    printf 'Build the browser authentication sample in Release before running this smoke test.\n' >&2
    exit 1
fi

work=$(mktemp -d)
pid=
browser_pid=
cleanup() {
    if [[ -n "$browser_pid" ]]; then
        kill "$browser_pid" 2>/dev/null || true
        wait "$browser_pid" 2>/dev/null || true
    fi
    if [[ -n "$pid" ]]; then
        kill "$pid" 2>/dev/null || true
        wait "$pid" 2>/dev/null || true
    fi
    # Chrome終了直後は子プロセスがプロファイルに書き込んでいる場合がある。
    for attempt in {1..4}; do
        if rm -rf -- "$work" 2>/dev/null; then
            return
        fi
        sleep 0.5
    done
    rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# サンプルのDB・秘密鍵・招待リンクをチェックアウトや利用者の証明書ストアに残さない。
umask 077
export HOME="$work/home" DOTNET_CLI_HOME="$work/home"
export XDG_DATA_HOME="$work/home/.local/share" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export XDG_RUNTIME_DIR="$work/runtime"
mkdir -p -- "$HOME" "$XDG_RUNTIME_DIR"
export ASPNETCORE_CONTENTROOT="$work" DOTNET_CONTENTROOT="$work"
cd -- "$work"
dotnet dev-certs https --export-path "$work/localhost.pem" --format PEM

# 招待リンクは初回だけ発行する。失敗時にもリンクを含む出力は表示しない。
if ! timeout 30s dotnet "$sample" initialize >initialize.log 2>&1 ||
    [[ ! -s .local/auth.db ]] ||
    ! grep -qE '^https://localhost:7443/auth/enroll#token=[A-Za-z0-9_-]{43}$' initialize.log; then
    printf 'Sample database initialization or initial enrollment link failed.\n' >&2
    exit 1
fi
if ! timeout 30s dotnet "$sample" initialize >repeat.log 2>&1 ||
    ! grep -Fxq '初期管理者は作成済みです。' repeat.log ||
    grep -q '^https://' repeat.log; then
    printf 'Sample initialization did not preserve the existing administrator.\n' >&2
    exit 1
fi

dotnet "$sample" >server.log 2>&1 &
pid=$!
curl_options=(--disable --noproxy '*' --silent --show-error --max-time 2 --cacert "$work/localhost.pem"
    --output /dev/null --write-out '%{http_code}')
login_status=
for ((attempt = 0; attempt < 40; attempt++)); do
    if ! kill -0 "$pid" 2>/dev/null; then
        break
    fi
    if login_status=$(curl "${curl_options[@]}" "$origin/auth/login" 2>/dev/null) && [[ "$login_status" == 200 ]]; then
        break
    fi
    sleep 0.25
done
if [[ "$login_status" != 200 ]]; then
    printf 'Sample failed to serve the login page over verified HTTPS.\n' >&2
    cat server.log >&2
    exit 1
fi

status=$(curl "${curl_options[@]}" "$origin/sample/whoami")
if [[ "$status" != 401 ]]; then
    printf 'Expected 401 from the unauthenticated sample API, got %s.\n' "$status" >&2
    exit 1
fi
printf 'Browser authentication sample: database initialized, enrollment link issued once, HTTPS login page returned 200 and protected API returned 401.\n'

if [[ $# -eq 1 ]]; then
    chromium=${CHROMIUM:-chromium}
    if ! command -v "$chromium" >/dev/null || ! command -v node >/dev/null; then
        printf 'The browser flow requires Chromium (or CHROMIUM=/path/to/chrome) and Node.js 22 or newer.\n' >&2
        exit 1
    fi
    # この起動で作ったテスト証明書の公開鍵だけを許可する。普段のChromeプロファイルは開かない。
    spki=$(node -p 'const { X509Certificate, createHash } = require("node:crypto");
        const key = new X509Certificate(require("node:fs").readFileSync("localhost.pem")).publicKey;
        createHash("sha256").update(key.export({ type: "spki", format: "der" })).digest("base64")')
    "$chromium" --headless --no-first-run --no-default-browser-check --disable-background-networking \
        --no-proxy-server --remote-debugging-port=0 --user-data-dir="$work/chromium" \
        --ignore-certificate-errors-spki-list="$spki" about:blank >chromium.log 2>&1 &
    browser_pid=$!
    if ! timeout 60s node "$root/tests/Monetail.Api.Tests/browser-authentication-sample-flow.mjs" "$work"; then
        printf 'The browser authentication flow failed. Check that Chromium can run headless in this environment.\n' >&2
        exit 1
    fi
fi
