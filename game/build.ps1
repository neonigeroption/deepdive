$ErrorActionPreference='Stop'
$sys = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $sys 'csc.exe'
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
$md = Get-ChildItem -LiteralPath $sdk -Directory | Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if(!$md){throw "Windows 10/11 SDK metadata missing"}
$out = Join-Path $PSScriptRoot 'bin'
[void](New-Item -ItemType Directory -Force -Path $out)
$target=Join-Path $out 'DeepDive.Game.exe'
$sources=Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
$refs=@('/nologo','/target:winexe','/platform:x64','/codepage:65001','/optimize+','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Web.Extensions.dll','/r:System.Runtime.dll','/r:System.Runtime.InteropServices.WindowsRuntime.dll','/r:System.Runtime.WindowsRuntime.dll',"/r:$md","/out:$target")
& $csc @refs @sources
if($LASTEXITCODE -ne 0){throw "csc failed"}
Write-Output $target
