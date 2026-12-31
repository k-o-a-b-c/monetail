#Requires -Version 7.0
using namespace System.Security.Cryptography.X509Certificates
param (
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][string]$CertificateOutput
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/signing-checks.ps1"

if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -ne 'workflow_dispatch' -or $env:GITHUB_REF -ne 'refs/heads/main') {
    throw '署名は GitHub ホストの一時 Windows ランナー上で main から手動実行してください。'
}
$fingerprint = $env:MONETAIL_SIGNER_SHA256
$timestamp = $env:MONETAIL_TIMESTAMP_URL
Assert-SigningConfiguration $fingerprint $timestamp
$path = (Resolve-Path -LiteralPath $Bundle).Path
if ([IO.Path]::GetExtension($path) -ne '.msixbundle' -or (Test-Path -LiteralPath $CertificateOutput)) {
    throw '入力は MSIX Bundle、出力は未作成の公開証明書に限ります。'
}
$kits = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$tool = Get-ChildItem "$kits/bin/*/x64/signtool.exe" -File |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (!$tool) {
    throw 'Windows SDK の x64 版 SignTool が見つかりません。'
}

$certs = [X509Certificate2Collection]::new()
try {
    if (!$env:MONETAIL_PFX_BASE64 -or !$env:MONETAIL_PFX_PASSWORD) {
        throw '署名用 Environment の Secrets が設定されていません。'
    }
    # PFX はファイルに書かず、パスワードも外部コマンドに渡さない。
    $bytes = [Convert]::FromBase64String($env:MONETAIL_PFX_BASE64)
    $certs.Import($bytes, $env:MONETAIL_PFX_PASSWORD, [X509KeyStorageFlags]::UserKeySet)
}
catch {
    foreach ($cert in $certs) { $cert.Dispose() }
    throw '署名用 PFX を読み込めません。'
}
finally {
    $env:MONETAIL_PFX_BASE64 = $null
    $env:MONETAIL_PFX_PASSWORD = $null
    if ($bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
}

$my = [X509Store]::new('My', 'CurrentUser')
$trust = [X509Store]::new('Root', 'CurrentUser')
$addedKey = $addedTrust = $false
try {
    if ($certs.Count -ne 1) { throw 'PFX は製品署名用の証明書1件に限定します。' }
    $signer = $certs[0]
    Assert-SigningCertificate $signer $fingerprint
    $public = [X509Certificate2]::new($signer.RawData)
    $my.Open('ReadWrite')
    $trust.Open('ReadWrite')
    if ($my.Certificates.Find('FindByThumbprint', $signer.Thumbprint, $false).Count -or
        $trust.Certificates.Find('FindByThumbprint', $public.Thumbprint, $false).Count) {
        throw '一時ランナーの証明書ストアに既存の証明書があるため、変更しません。'
    }
    # UserKeySet の一時鍵を子プロセスの SignTool が選べるようにする。PersistKeySet は使わない。
    $my.Add($signer)
    $addedKey = $true
    & $tool sign /fd SHA256 /tr $timestamp /td SHA256 /s My /sha1 $signer.Thumbprint $path
    Assert-SignToolSuccess $LASTEXITCODE

    # 自己署名の検証用に、確認済みの公開 CER だけを一時的に信頼する。利用者 PC の設定ではない。
    $trust.Add($public)
    $addedTrust = $true
    & $tool verify /pa /all /tw $path
    Assert-SignToolSuccess $LASTEXITCODE
    Assert-VerifiedSignature (Get-AuthenticodeSignature -LiteralPath $path) $fingerprint
    $stream = [IO.File]::Open($CertificateOutput, [IO.FileMode]::CreateNew)
    try {
        $stream.Write($public.RawData, 0, $public.RawData.Length)
    }
    finally { $stream.Dispose() }
}
finally {
    try {
        if ($addedTrust) { $trust.Remove($public) }
    }
    finally {
        try {
            if ($addedKey) { $my.Remove($signer) }
        }
        finally {
            $trust.Dispose()
            $my.Dispose()
            if ($public) { $public.Dispose() }
            foreach ($cert in $certs) { $cert.Dispose() }
        }
    }
}
