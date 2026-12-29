param([switch]$Test, [switch]$Benchmark)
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
$speech=Get-ChildItem -Path "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll" -File | Select-Object -First 1
if(!$speech){throw 'System.Speech is required'}
$overlay=Join-Path $PSScriptRoot '..\overlay\DeepDiveOverlay.cs'
$refs+=@('/define:FUSION','/main:DeepDive.Play.Startup',"/lib:$sys\WPF",("/r:"+$speech.FullName),'/r:UIAutomationClient.dll','/r:UIAutomationTypes.dll','/r:WindowsBase.dll')
$assets=Join-Path $PSScriptRoot '..\assets'
$refs+=@("/win32icon:$assets\DeepDive.ico","/resource:$assets\DeepDive-Play.ico,DeepDive.Play.ico")
if($Test -or $Benchmark){
    $refs=$refs | Where-Object { $_ -notmatch '^/(out|target|main):' }
    $target=Join-Path $out 'GameChecks.exe'
    $refs+=@('/target:exe','/main:DeepDive.Play.GameChecks',"/out:$target")
    $sources+=Join-Path $PSScriptRoot 'tests\GameChecks.cs'
}
& $csc /utf8output @refs @sources $overlay
if($LASTEXITCODE -ne 0){throw "csc failed"}
if($Benchmark){ & $target --bench } elseif($Test){ & $target } else { Write-Output $target }
if($LASTEXITCODE -ne 0){throw "Game checks failed"}
