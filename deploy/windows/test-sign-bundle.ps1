#Requires -Version 7.0
# 公開メタデータの判定だけを試す。証明書、秘密鍵、時刻サーバー、ストアを使わない。
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/signing-checks.ps1"

function Assert-Rejected([string]$Description, [scriptblock]$Action) {
    try { & $Action } catch { return }
    throw "拒否されませんでした: $Description"
}

$pin = '1' * 64
$tsa = 'https://timestamp.example.invalid/rfc3161'
Assert-SigningConfiguration $pin $tsa
Assert-Rejected '未設定' { Assert-SigningConfiguration '' $tsa }
Assert-Rejected '非HTTPS' { Assert-SigningConfiguration $pin 'http://timestamp.example.invalid' }
Assert-Rejected '相対URL' { Assert-SigningConfiguration $pin '/timestamp' }
Assert-Rejected '資格情報入りURL' { Assert-SigningConfiguration $pin 'https://name@timestamp.example.invalid/' }
Assert-SignToolSuccess 0
Assert-Rejected 'SignTool のエラー' { Assert-SignToolSuccess 1 }
Assert-Rejected 'SignTool の警告' { Assert-SignToolSuccess 2 }

$codeSigning = [pscustomobject]@{ Value = '1.3.6.1.5.5.7.3.3' }
$cert = [pscustomobject]@{
    Subject = 'CN=Monetail'
    Issuer = 'CN=Monetail'
    HasPrivateKey = $true
    NotBefore = [DateTime]::UtcNow.AddDays(-1)
    NotAfter = [DateTime]::UtcNow.AddDays(1)
    Extensions = @{
        '2.5.29.37' = [pscustomobject]@{ EnhancedKeyUsages = @($codeSigning) }
        '2.5.29.15' = [pscustomobject]@{ KeyUsages = [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature }
        '2.5.29.19' = [pscustomobject]@{ CertificateAuthority = $false }
    }
}
$cert | Add-Member ScriptMethod GetCertHashString {
    param ([Security.Cryptography.HashAlgorithmName]$Algorithm)
    if ($Algorithm.Name -ne 'SHA256') { throw 'Unexpected hash algorithm.' }
    return '1' * 64
}
Assert-SigningCertificate $cert $pin
Assert-Rejected '別の証明書' { Assert-SigningCertificate $cert ('2' * 64) }
$cert.Subject = 'OU=Other, CN=Monetail'
Assert-Rejected 'Subject の部分一致' { Assert-SigningCertificate $cert $pin }
$cert.Subject = 'CN=Monetail'
$codeSigning.Value = '1.3.6.1.5.5.7.3.1'
Assert-Rejected 'コード署名用途なし' { Assert-SigningCertificate $cert $pin }
$codeSigning.Value = '1.3.6.1.5.5.7.3.3'
$cert.NotAfter = [DateTime]::UtcNow.AddMinutes(-1)
Assert-Rejected '期限切れ' { Assert-SigningCertificate $cert $pin }

$signature = [pscustomobject]@{
    Status = 'Valid'
    SignatureType = 'Authenticode'
    SignerCertificate = $cert
    TimeStamperCertificate = [pscustomobject]@{}
}
Assert-VerifiedSignature $signature $pin
Assert-Rejected '署名者不一致' { Assert-VerifiedSignature $signature ('2' * 64) }
$signature.Status = 'HashMismatch'
Assert-Rejected '署名不整合' { Assert-VerifiedSignature $signature $pin }
$signature.Status = 'Valid'
$signature.SignatureType = 'Catalog'
Assert-Rejected '埋め込み署名ではない' { Assert-VerifiedSignature $signature $pin }
$signature.SignatureType = 'Authenticode'
$signature.TimeStamperCertificate = $null
Assert-Rejected 'タイムスタンプなし' { Assert-VerifiedSignature $signature $pin }
Write-Output '署名の事前・事後検査に成功しました（実署名なし）。'
