# Builds CardVault.dll with Unity's C# compiler and installs it into the r2modman Default profile.
$ErrorActionPreference = 'Stop'
$here     = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc      = 'C:\Program Files\Unity\Editor\Data\Tools\Roslyn\csc.exe'
$managed  = 'C:\Program Files (x86)\Steam\steamapps\common\Inscryption\Inscryption_Data\Managed'
$profile  = "$env:APPDATA\r2modmanPlus-local\Inscryption\profiles\Default"
$install  = "$profile\BepInEx\plugins\CardVault"

$refs = @()
$refs += Get-ChildItem $managed -Filter *.dll | ForEach-Object { "-r:$($_.FullName)" }
$refs += "-r:$profile\BepInEx\core\BepInEx.dll"
$refs += "-r:$profile\BepInEx\core\0Harmony.dll"
$refs += "-r:$profile\BepInEx\plugins\API_dev-API\InscryptionAPI.dll"

New-Item -ItemType Directory -Force "$here\bin" | Out-Null
& $csc -nologo -noconfig -nostdlib -target:library -langversion:7.3 -optimize+ -debug- `
    "-out:$here\bin\CardVault.dll" @refs "$here\CardVault.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE)" }

New-Item -ItemType Directory -Force $install | Out-Null
Copy-Item "$here\bin\CardVault.dll" "$install\CardVault.dll" -Force
Write-Output "Built and installed: $install\CardVault.dll"
