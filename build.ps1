# Builds CoolTokenUsageRing.exe (C#, .NET Framework 4.8).
# Needs the C# compiler that comes with Visual Studio or the free Visual Studio Build Tools.
param([string]$Csc)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $here 'CoolTokenUsageRing.exe'

if (-not $Csc) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) { $Csc = & $vswhere -latest -products * -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1 }
}
if (-not $Csc -or -not (Test-Path $Csc)) {
    throw 'csc.exe not found. Install the Visual Studio Build Tools, or run: .\build.ps1 -Csc <path to csc.exe>'
}

Get-Process CoolTokenUsageRing -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

& $Csc -nologo -target:winexe -optimize+ -langversion:latest -out:"$out" `
    -r:"$fw\System.dll" -r:"$fw\System.Core.dll" -r:"$fw\System.Drawing.dll" -r:"$fw\System.Windows.Forms.dll" `
    -r:"$fw\WPF\UIAutomationClient.dll" -r:"$fw\WPF\UIAutomationTypes.dll" -r:"$fw\WPF\WindowsBase.dll" `
    (Join-Path $here 'src\Program.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Host "OK: $out"
