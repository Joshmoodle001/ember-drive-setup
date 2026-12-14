# Rebuild locally on x64 Windows with the installed .NET Framework compiler.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'Build on an x64 Windows desktop.' }
$compiler=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'The .NET Framework x64 build compiler was not found.' }
$stage=Join-Path $PSScriptRoot ('DriveSetup.exe.'+[guid]::NewGuid().ToString('N')+'.tmp')
$target=Join-Path $PSScriptRoot 'DriveSetup.exe'
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler '/nologo' '/langversion:5' '/target:winexe' '/platform:x64' '/optimize+' '/warnaserror+' '/codepage:65001' '/reference:System.Web.Extensions.dll' '/reference:System.Windows.Forms.dll' '/reference:System.Drawing.dll' '/resource:Engine.ps1,DriveSetup.Engine.ps1' '/win32manifest:app.manifest' '/win32icon:DriveSetup.ico' "/out:$stage" 'DriveSetup.cs'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $stage -PathType Leaf)) { throw 'Build failed; existing output kept.' }
    Move-Item -LiteralPath $stage -Destination $target -Force
    Get-FileHash -LiteralPath $target -Algorithm SHA256
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $stage -PathType Leaf) { Remove-Item -LiteralPath $stage }
}
