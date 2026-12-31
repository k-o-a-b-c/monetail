# SignTool の 2（警告）も、タイムスタンプの欠落などを含むため不合格。
function Assert-SignToolSuccess([int]$ExitCode) {
    if ($ExitCode -ne 0) {
        throw "SignTool の検査に失敗しました（終了コード $ExitCode）。"
    }
}

function Assert-SigningConfiguration([string]$Fingerprint, [string]$TimestampUrl) {
    if ($Fingerprint -notmatch '^[0-9a-fA-F]{64}\z') {
        throw '承認済みの署名証明書の SHA-256 が必要です。'
    }
    $url = $null
    if (![Uri]::TryCreate($TimestampUrl, [UriKind]::Absolute, [ref]$url) -or
        $url.Scheme -ne 'https' -or $url.UserInfo -or $url.Fragment) {
        throw '承認済みの RFC 3161 サービスの HTTPS URL が必要です。'
    }
}

function Assert-SigningCertificate($Cert, [string]$Fingerprint) {
    $now = [DateTime]::UtcNow
    if (!$Cert.HasPrivateKey -or $Cert.Subject -cne 'CN=Monetail' -or $Cert.Issuer -cne $Cert.Subject -or
        $Cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ne $Fingerprint -or
        $now -lt $Cert.NotBefore.ToUniversalTime() -or $now -ge $Cert.NotAfter.ToUniversalTime()) {
        throw '署名証明書の秘密鍵・識別子・指紋または有効期間が正しくありません。'
    }
    $eku = $Cert.Extensions['2.5.29.37']
    $usage = $Cert.Extensions['2.5.29.15']
    if (!$eku -or $eku.EnhancedKeyUsages.Value -notcontains '1.3.6.1.5.5.7.3.3' -or
        !$usage -or !($usage.KeyUsages -band [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature) -or
        $Cert.Extensions['2.5.29.19'].CertificateAuthority) {
        throw 'コード署名用のエンド証明書ではありません。'
    }
}

function Assert-VerifiedSignature($Signature, [string]$Fingerprint) {
    if ($Signature.Status -ne 'Valid' -or $Signature.SignatureType -ne 'Authenticode' -or
        !$Signature.SignerCertificate -or !$Signature.TimeStamperCertificate -or
        $Signature.SignerCertificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ne $Fingerprint) {
        throw 'Bundle の埋め込み署名・署名者またはタイムスタンプが正しくありません。'
    }
}
