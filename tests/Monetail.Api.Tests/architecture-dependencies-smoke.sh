#!/usr/bin/env bash
set -euo pipefail

repo_root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cp "$repo_root/src/Directory.Build.targets" "$fixture/Directory.Build.targets"

write_project() {
    local name=$1
    local items=${2:-}
    mkdir -p "$fixture/$name"
    cat > "$fixture/$name/$name.csproj" <<PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  $items
</Project>
PROJECT
}

must_reject() {
    local project=$1 configuration=$2 code=$3 reference=$4
    local log="$fixture/build.log"
    if dotnet build "$fixture/$project/$project.csproj" -c "$configuration" --no-restore -m:1 -nr:false -p:UseSharedCompilation=false > "$log" 2>&1; then
        printf 'Dependency check unexpectedly accepted %s (%s)\n' "$project" "$reference" >&2
        cat "$log" >&2
        return 1
    fi
    if ! grep -F "error $code:" "$log" | grep -Fq "$reference"; then
        cat "$log" >&2
        return 1
    fi
    printf '%s rejects %s (%s)\n' "$project" "$reference" "$code"
}

write_project Monetail.Api
write_project Monetail.WinUI
write_project Monetail.Authentication '<ItemGroup><ProjectReference Include="../Monetail.Api/Monetail.Api.csproj" /></ItemGroup>'
write_project Monetail.Windows.Authentication '<ItemGroup><ProjectReference Include="../Monetail.WinUI/Monetail.WinUI.csproj" /></ItemGroup>'
write_project Monetail.Calculations "<ItemGroup Condition=\"'\$(Configuration)' == 'Debug'\"><PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.3\" /></ItemGroup>"
write_project ExternalControls '<ItemGroup><ProjectReference Include="../Monetail.WinUI/Monetail.WinUI.csproj" /></ItemGroup>'
write_project Monetail.Windows.Client '<ItemGroup><ProjectReference Include="../ExternalControls/ExternalControls.csproj" /></ItemGroup>'
write_project Monetail.Windows.Presentation '<ItemGroup><Reference Include="System.Windows.Forms" /></ItemGroup>'

for project in Monetail.Authentication Monetail.Windows.Authentication Monetail.Calculations Monetail.Windows.Client Monetail.Windows.Presentation; do
    dotnet restore "$fixture/$project/$project.csproj" -p:Configuration=Release --verbosity quiet
done

# ソースのないfixtureで、使用前の参照も拒否することを確認する。
dotnet build "$fixture/Monetail.Calculations/Monetail.Calculations.csproj" -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --verbosity quiet
must_reject Monetail.Authentication Release MNTARCH001 Monetail.Api.csproj
must_reject Monetail.Windows.Authentication Release MNTARCH001 Monetail.WinUI.csproj
must_reject Monetail.Calculations Debug MNTARCH002 Newtonsoft.Json
must_reject Monetail.Windows.Client Release MNTARCH003 Monetail.WinUI
must_reject Monetail.Windows.Presentation Release MNTARCH003 System.Windows.Forms
