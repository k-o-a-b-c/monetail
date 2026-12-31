#Requires -Version 7.0
param (
    [Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$projectDir = (Resolve-Path "$PSScriptRoot/../../src/Monetail.WinUI").Path
$project = Join-Path $projectDir 'Monetail.WinUI.csproj'
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$bundle = Join-Path $output "Monetail_${Version}.msixbundle"
if (Test-Path -LiteralPath $bundle) {
    throw "既存のBundleを上書きしません: $bundle"
}

$kits = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$makeAppx = Get-ChildItem "$kits/bin/*/x64/makeappx.exe" -File |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (!$makeAppx) {
    throw 'Windows SDKのx64版MakeAppxが見つかりません。'
}

$work = [IO.Directory]::CreateTempSubdirectory('monetail-msix-').FullName
try {
    $packages = [IO.Directory]::CreateDirectory((Join-Path $work 'packages')).FullName
    # タグの版を一時マニフェストだけに反映し、追跡中のひな形には書き戻さない。
    [xml]$manifest = Get-Content "$projectDir/Packaging/Package.appxmanifest" -Raw -Encoding utf8
    $manifest.Package.Identity.SetAttribute('Version', $Version.ToString())
    $inputManifest = Join-Path $work 'Package.appxmanifest'
    $manifest.Save($inputManifest)

    foreach ($architecture in @('x64', 'arm64')) {
        $packageDir = Join-Path $work $architecture
        # 各RIDのPRI・XAML・ランタイム登録を含むパッケージ生成はWinUI SDKへ委譲する。
        dotnet publish $project -c Release -r "win-$architecture" "-p:Platform=$architecture" `
            -p:MonetailMsix=true "-p:MonetailAppxManifest=$inputManifest" `
            -p:GenerateAppxPackageOnBuild=true -p:UapAppxPackageBuildMode=SideloadOnly `
            -p:AppxBundle=Never "-p:AppxPackageDir=$packageDir/"
        if ($LASTEXITCODE -ne 0) {
            throw "$architecture のMSIX生成に失敗しました。"
        }
        $package = @(Get-ChildItem -LiteralPath $packageDir -Recurse -File -Filter '*.msix')
        if ($package.Count -ne 1) {
            throw "$architecture の製品MSIXが1個ではありません: $($package.Count)"
        }
        Copy-Item -LiteralPath $package[0].FullName -Destination "$packages/Monetail_$architecture.msix"
    }

    $temporaryBundle = Join-Path $work "Monetail_${Version}.msixbundle"
    & $makeAppx bundle /d $packages /p $temporaryBundle /bv $Version /o
    if ($LASTEXITCODE -ne 0) {
        throw '未署名MSIX Bundleの生成に失敗しました。'
    }
    [IO.File]::Move($temporaryBundle, $bundle)
    Write-Output $bundle
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
