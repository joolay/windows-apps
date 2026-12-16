# Makes ..\dist\update.json for the installer in ..\dist, signed with the owner's key. Run build.ps1 first.
# Upload the installer first and update.json after it, both to ds-viewer-sync/download/. Programs already installed then fetch it by themselves.
# The key (private\update-key.xml) never goes on GitHub. Keep a copy in a safe place: without it, installed programs refuse every later update.
param([Parameter(Mandatory = $true)][string[]]$Notes, [string]$Key = "$PSScriptRoot\private\update-key.xml", [string]$Dist = (Join-Path (Split-Path $PSScriptRoot) 'dist'))
$ErrorActionPreference = 'Stop'; $setup = Get-Item -LiteralPath (Join-Path $Dist 'DS Viewer Sync Setup.exe'); $v = [version]$setup.VersionInfo.FileVersion; $version = $v.ToString(3)
$hash = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); $n = "`n"; $text = 'DS Viewer Sync update' + $n + $version + $n + $setup.Length + $n + $hash + $n + ($Notes -join $n)
$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider; $rsa.PersistKeyInCsp = $false; $rsa.FromXmlString([IO.File]::ReadAllText($Key)); $sig = [Convert]::ToBase64String($rsa.SignData([Text.Encoding]::UTF8.GetBytes($text), 'SHA256')); $rsa.Dispose()
$json = [ordered]@{ version = $version; size = $setup.Length; sha256 = $hash; notes = @($Notes); signature = $sig } | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $Dist 'update.json'), $json, (New-Object Text.UTF8Encoding $false)); Write-Output "update.json for version $version"
