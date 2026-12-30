#requires -Version 7.4
[CmdletBinding()]
param([switch]$Publish, [string]$NotesFile)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Write-UpdateManifest.ps1')
Push-Location -LiteralPath $root
try {
    $project = 'DailyReflectionTray/DailyReflectionTray.csproj'
    $tag = 'v' + ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
    if ($tag -cnotmatch '^v\d+\.\d+\.\d+$') { throw 'Expected vMAJOR.MINOR.PATCH' }
    $keyPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AI LAB\DailyReflectionTray\Signing\release-p256.dpapi'
    if (!(Test-Path -LiteralPath $keyPath -PathType Leaf)) { throw 'Use the original Windows signing profile. Do not create a replacement key.' }
    $repo = 'smhrd-ai-lab/dr-tray'
    if ($Publish) {
        if (!$NotesFile -or !(Test-Path -LiteralPath $NotesFile -PathType Leaf)) { throw 'Provide -NotesFile.' }
        $gh = (Get-Command gh.exe -ErrorAction SilentlyContinue).Source
        if (!$gh) { $gh = Join-Path $env:LOCALAPPDATA 'Programs\GitHub CLI\bin\gh.exe' }
        if ((git status --porcelain) -or (git rev-parse HEAD) -ne (git rev-parse "$tag^{}")) {
            throw 'Publish from a clean tagged commit.'
        }
        $remoteCommit = & $gh api "repos/$repo/commits/$tag" --jq .sha
        if ($remoteCommit -ne (git rev-parse HEAD)) { throw 'Remote tag does not match this checkout.' }
    }

    $publishDir = Join-Path $root "artifacts/publish/$tag"
    $delivery = Join-Path $root "artifacts/releases/$tag"
    $null = [IO.Directory]::CreateDirectory($delivery)
    dotnet build DailyReflectionTray.slnx -c Release
    dotnet run --project Tests -c Release --no-build
    dotnet run --project Tests -c Release --no-build -- browser
    dotnet publish $project -c Release --no-restore -o $publishDir
    $exe = Join-Path $delivery 'DailyReflectionTray.exe'
    Copy-Item -LiteralPath (Join-Path $publishDir 'DailyReflectionTray.exe') -Destination $exe
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -cne $tag) { throw 'EXE version mismatch.' }
    $smoke = Start-Process -FilePath $exe -ArgumentList '--verify-bundle' -WindowStyle Hidden -Wait -PassThru
    if ($smoke.ExitCode -ne 0) { throw "Bundle check failed ($($smoke.ExitCode))." }

    $signer = [Security.Cryptography.ECDsa]::Create()
    try {
        $bytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyPath),
            $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        try { $signer.ImportPkcs8PrivateKey($bytes, [ref]$null) }
        finally { [array]::Clear($bytes) }
        $pub = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
        if (!(Get-Content -LiteralPath 'DailyReflectionTray/UpdateFeed.cs' -Raw).Contains('PublicKey = "' + $pub + '"')) {
            throw 'The signing key does not match the pinned update key.'
        }
        Write-UpdateManifest -Directory $delivery -Signer $signer
    }
    finally { $signer.Dispose() }
    dotnet run --project Tests -c Release --no-build -- verify-release $delivery

    $guide = Join-Path $delivery "DailyReflectionTray-$tag-guide-ko.txt"
    Copy-Item -LiteralPath '사용안내.txt' -Destination $guide
    $assets = @($exe, (Join-Path $delivery 'update.json'), $guide)
    foreach ($ext in @('html','pdf')) {
        $manual = Get-ChildItem -LiteralPath 'docs' -Filter "DailyReflectionTray-v*-manual-ko.$ext" |
            Sort-Object { [version]($_.BaseName.Split('-')[1].TrimStart('v')) } -Descending | Select-Object -First 1
        if ($manual) {
            Copy-Item -LiteralPath $manual.FullName -Destination $delivery
            $assets += (Join-Path $delivery $manual.Name)
        }
    }
    Get-FileHash -LiteralPath $assets -Algorithm SHA256 | Select-Object Hash, @{n='Asset';e={Split-Path $_.Path -Leaf}}
    if ($Publish) {
        & $gh release create $tag @assets --repo $repo --verify-tag --draft --title "데일리 리플렉션 강사용 트레이 $tag" --notes-file $NotesFile
        $release = & $gh release view $tag --repo $repo --json assets,isDraft | ConvertFrom-Json
        if (!$release.isDraft -or $release.assets.Count -ne $assets.Count) { throw 'Unexpected release.' }
        foreach ($file in $assets) {
            $asset = @($release.assets | Where-Object name -CEQ (Split-Path $file -Leaf))
            if ($asset.Count -ne 1 -or $asset[0].digest -ne ('sha256:' + (Get-FileHash -LiteralPath $file).Hash)) {
                throw 'Draft asset mismatch. Check the draft before publishing.'
            }
        }
        & $gh release edit $tag --repo $repo --draft=false --latest
    }
}
finally { Pop-Location }
