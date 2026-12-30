# Requires PowerShell 7. The caller owns the private key and its lifetime.
function Write-UpdateManifest {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][Security.Cryptography.ECDsa]$Signer
    )
    $asset = 'DailyReflectionTray.exe'
    $exe = Get-Item -LiteralPath (Join-Path $Directory $asset)
    $version = $exe.VersionInfo.ProductVersion
    if ($version -cnotmatch '^v(\d+\.\d+\.\d+)$') { throw 'Unexpected product version.' }
    $version = $Matches[1]
    $sha = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = $exe.Length.ToString([Globalization.CultureInfo]::InvariantCulture)
    $data = [Text.Encoding]::UTF8.GetBytes("DailyReflectionTray/win-x64/v1`n$version`n$asset`n$size`n$sha`n")
    $signature = $Signer.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
    $doc = [ordered]@{
        version = $version
        file = $asset
        size = $exe.Length
        sha256 = $sha
        signature = [Convert]::ToBase64String($signature)
    }
    $doc | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Directory 'update.json') -Encoding utf8NoBOM
}
