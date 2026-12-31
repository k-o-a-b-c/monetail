# Windows製品配布資材の組み立て

[製品仕様（DEC-526）](../../docs/architecture/winui.md#製品配布更新削除dec-526)に基づく、署名・インストールを伴わないWindows用のビルド手順。リポジトリのルートで、.NET 11 SDK、Windows SDK（MakeAppx）、Python 3を用いて実行する。

```powershell
$tag = 'v1.0.0'  # 配布時はリリースタグ。CIでは検証用の版を明示する。
$base = 'https://monetail.example.invalid/windows'  # 配布先ディレクトリのHTTPS URL
$out = Join-Path $env:TEMP 'monetail-unsigned'  # 新しいビルド用ディレクトリ
$version = python deploy/windows/appinstaller.py $tag $base $out
if ($LASTEXITCODE) { throw 'App Installerの生成に失敗しました。' }
& ./deploy/windows/build-bundle.ps1 -Version $version -OutputDirectory $out
python -X utf8 deploy/windows/verify_package.py $out $tag $base
```

生成物は `Monetail_<Version>.msixbundle` と `Monetail.appinstaller`。Windows CIでは予約済みの検証URLを使い、配布先へは接続しない。Bundleと構成パッケージを開き、製品EXEのCPU、.NET・WinUIランタイム、外部MSIX依存の有無、識別子・版・最低OS、App InstallerのURLと更新条件を照合する。別の通常WinUI CIは開発ビルドの起動と画面操作を検査する。

未署名の検証用生成物はインストール・配布しない。このビルドには証明書の生成・登録、署名・タイムスタンプ、GitHub Releases公開、NAS配置、OSでの初回導入・更新・削除は含まない。[署名・公開の手動手順](../../docs/deployment/windows-release.md)は別に扱う。配布時の検証項目は[台帳](../../docs/specs/winui/screen-inventory.md#配布更新アンインストール)に残す。
