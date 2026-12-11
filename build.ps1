# Builds app\CS2Panel.exe from src\CS2Panel.cs with the C# compiler that ships with Windows (.NET Framework 4.x).
# No Visual Studio or .NET SDK needed. Usage:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }
& $csc /nologo /codepage:65001 /target:winexe /optimize+ /out:"$PSScriptRoot\app\CS2Panel.exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll "$PSScriptRoot\src\CS2Panel.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Host 'Built app\CS2Panel.exe'
