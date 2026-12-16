#!/usr/bin/env bash
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
sample="$root/samples/Authentication.Browser/bin/Release/net11.0/Monetail.Authentication.BrowserSample.dll"
origin=https://localhost:7443
if [[ ! -f "$sample" ]]; then
    printf 'Build the browser authentication sample in Release before running this smoke test.\n' >&2
    exit 1
fi

work=$(mktemp -d)
pid=
cleanup() {
    if [[ -n "$pid" ]]; then
        kill "$pid" 2>/dev/null || true
        wait "$pid" 2>/dev/null || true
    fi
    rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# サンプルのDB・秘密鍵・招待リンクをチェックアウトや利用者の証明書ストアに残さない。
umask 077
export HOME="$work/home" DOTNET_CLI_HOME="$work/home"
export XDG_DATA_HOME="$work/home/.local/share" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
mkdir -p -- "$HOME"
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
