#requires -Version 7.4
# Real executable replacement in an isolated copy. Never signs a test build with the release key.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'tools/Write-UpdateManifest.ps1')
$artifacts = [IO.Path]::GetFullPath((Join-Path $root 'artifacts'))
$run = Join-Path $artifacts ('upgrade-test-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($run)
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $src = Join-Path $run 'src'
    $null = [IO.Directory]::CreateDirectory($src)
    $project = Join-Path $src 'Probe.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>DailyReflectionTray</AssemblyName>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <PublishSingleFile>true</PublishSingleFile>
    <SelfContained>true</SelfContained>
    <IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>
    <EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>
    <InformationalVersion>v$(Version)</InformationalVersion>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $project
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UpdateProbe.cs') -Destination $src
    foreach ($name in @('AppInfo.cs','UpdateInstaller.cs')) {
        Copy-Item -LiteralPath (Join-Path $root "DailyReflectionTray/$name") -Destination $src
    }
    $pub = [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
    $code = Get-Content -LiteralPath (Join-Path $root 'DailyReflectionTray/UpdateFeed.cs') -Raw
    ($code -replace 'const string PublicKey = "[^"]+";', ('const string PublicKey = "' + $pub + '";')) |
        Set-Content -LiteralPath (Join-Path $src 'UpdateFeed.cs')
    $old = Join-Path $run 'old'
    $new = Join-Path $run 'new'
    dotnet publish $project -v:q -c Release -p:Version=1.0.4 -p:NuGetAudit=false -o $old
    dotnet publish $project -v:q -c Release -p:Version=1.0.5 -p:NuGetAudit=false -o $new
    Write-UpdateManifest -Directory $new -Signer $key
    $cases = [ordered]@{
        success = 'v1.0.5 updated'
        rollback = 'v1.0.4 restored'
        busy = 'v1.0.4 deferred'
        blocked = 'v1.0.4 kept running'
        corrupt = 'v1.0.4 rejected'
        tamper = 'v1.0.4 kept running'
    }
    foreach ($case in $cases.Keys) {
        $work = Join-Path $run "시험 폴더 $case"
        $null = [IO.Directory]::CreateDirectory($work)
        $exe = Join-Path $work 'DailyReflectionTray.exe'
        Copy-Item -LiteralPath (Join-Path $old 'DailyReflectionTray.exe') -Destination $exe
        [IO.File]::WriteAllText((Join-Path $work 'case.txt'), $case)
        $p = Start-Process -FilePath $exe -WorkingDirectory $work -WindowStyle Hidden -PassThru
        if (!$p.WaitForExit(90000) -or $p.ExitCode -ne 0) { throw "Probe failed in $case (exit $($p.ExitCode))" }
        $result = Join-Path $work 'result.txt'
        $end = [datetime]::UtcNow.AddSeconds(35)
        while (!(Test-Path -LiteralPath $result) -and [datetime]::UtcNow -lt $end) { Start-Sleep -Milliseconds 100 }
        Start-Sleep -Milliseconds 350
        $actual = Get-Content -LiteralPath $result -Raw
        $expectedFolder = if ($case -eq 'success') { $new } else { $old }
        if ($actual -cne $cases[$case] -or
            (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath (Join-Path $expectedFolder 'DailyReflectionTray.exe')).Hash) {
            throw "Failed $case ($actual)"
        }
        Write-Output "PASS $case ($actual)"
    }
}
finally {
    $key.Dispose()
    $target = [IO.Path]::GetFullPath($run)
    if ([IO.Path]::GetDirectoryName($target) -eq $artifacts -and
        [IO.Path]::GetFileName($target) -cmatch '^upgrade-test-[a-f0-9]{32}$' -and
        !((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
