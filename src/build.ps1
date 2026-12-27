# Rebuilds the cursors and the app. Quit HK-cursor first.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
python "$PSScriptRoot\make_cursors.py"
if ($LASTEXITCODE) { throw 'Cursor build failed' }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ `
    "/out:$root\HK-cursor.exe" "/win32icon:$PSScriptRoot\app.ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.IO.Compression.dll `
    "/resource:$PSScriptRoot\cursors.zip,cursors.zip" "$PSScriptRoot\HK-cursor.cs" "$PSScriptRoot\Dynamic.cs"
if ($LASTEXITCODE) { throw 'App build failed' }
Write-Output "Built $root\HK-cursor.exe"
