#!/usr/bin/env bash
# Release ビルド、Node の playwright パッケージ、対応する Chromium、OpenSSL が必要。
# ブラウザーとホストはローカルの一時DB・キーのみ使用する。
set -euo pipefail
# 独立した一時DB・本人で既存回帰と流用回帰を検証する。製品の本人別通信上限は変えない。
if [[ $# -eq 0 ]]; then
    bash "${BASH_SOURCE[0]}" registration
    bash "${BASH_SOURCE[0]}" duplicates
    exit 0
fi
[[ $# -eq 1 && ( "$1" == registration || "$1" == duplicates ) ]] || exit 2
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
api="$root/src/Monetail.Api/bin/Release/net11.0/Monetail.Api.dll"
[[ -f "$api" ]] || { echo 'Build Monetail.Api in Release before this test.' >&2; exit 1; }
umask 077
work=$(mktemp -d)
pid=
cleanup() {
    if [[ -n "$pid" ]]; then kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; fi
    rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
cd "$work"
export HOME="$work" XDG_DATA_HOME="$work/data" DOTNET_CLI_HOME="$work"
export ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_CONTENTROOT="$work" DOTNET_CONTENTROOT="$work"
port=$(node -e 'const s = require("net").createServer(); s.listen(0, "127.0.0.1", () => {console.log(s.address().port); s.close();});')
export Passkeys__Origin="https://localhost:$port" Passkeys__RpId=localhost Passkeys__DataProtectionKeysPath="$work/keys"
export ConnectionStrings__Monetail="Data Source=$work/test.db"
export ASPNETCORE_URLS="https://127.0.0.1:$port"
for key in https signing encryption; do
    openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=localhost -addext 'subjectAltName=DNS:localhost' \
        -out "$key.pem" -keyout "$key.key" >/dev/null 2>&1
    openssl pkcs12 -export -in "$key.pem" -inkey "$key.key" -out "$key.pfx" -passout pass:browser-test
done
export ASPNETCORE_Kestrel__Certificates__Default__Path="$work/https.pfx"
export ASPNETCORE_Kestrel__Certificates__Default__Password=browser-test
export DesktopOAuth__SigningCertificatePath="$work/signing.pfx" DesktopOAuth__EncryptionCertificatePath="$work/encryption.pfx"
export DesktopOAuth__SigningCertificatePassword=browser-test DesktopOAuth__EncryptionCertificatePassword=browser-test
dotnet "$api" initialize-db >db.log
dotnet "$api" initialize-admin >invitation.log 2>initialize.log
dotnet "$api" >server.log 2>&1 &
pid=$!
for i in {1..150}; do
    kill -0 "$pid" || { echo 'Isolated API did not start.' >&2; exit 1; }
    curl -sf --noproxy '*' --cacert https.pem "$Passkeys__Origin/health" >/dev/null && break
    sleep .1
done
curl -sf --noproxy '*' --cacert https.pem "$Passkeys__Origin/health" >/dev/null
spki=$(openssl x509 -in https.pem -pubkey -noout | openssl pkey -pubin -outform DER | openssl dgst -sha256 -binary | openssl base64 -A)
node "$root/tests/Monetail.Api.Tests/browser-receipt-registration.mjs" "$work/invitation.log" "$spki" "$1"
