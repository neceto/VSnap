# Builds VSnap from source with the compiler included in Windows, installs it to
# %USERPROFILE%\VSnap, sets it to start at sign-in, and starts it.
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:USERPROFILE 'VSnap'
$exe = Join-Path $dir 'VSnap.exe'
$tmp = Join-Path $env:TEMP 'VSnap-build.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /platform:x64 "/out:$tmp" (Join-Path $PSScriptRoot 'VSnap.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

Get-Process VSnap -ErrorAction Ignore | Where-Object { $_.Path -eq $exe } | ForEach-Object {
    Stop-Process -Id $_.Id -Force
    $_.WaitForExit(5000) | Out-Null
}
New-Item -ItemType Directory -Force $dir | Out-Null
Move-Item $tmp $exe -Force
Set-ItemProperty $run -Name VSnap -Value "`"$exe`""
explorer.exe $exe
Write-Host "VSnap is installed in $dir and running. Look for its icon in the tray."