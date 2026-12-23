# Monta o Cometa.exe com o compilador que já vem no Windows. Uso: powershell -File montar.ps1 [-Versao 1.2.3] [-Teste]
param([string]$Versao = "", [string]$Repo = "", [switch]$Teste)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$props = Get-Content ..\android\gradle.properties
if (-not $Versao) { $Versao = (($props | Select-String '^versao=') -split '=')[1].Trim() }
if (-not $Repo) { $Repo = (($props | Select-String '^repo=') -split '=')[1].Trim() }
$chave = if (Test-Path ..\chave-publica.txt) { (Get-Content ..\chave-publica.txt -Raw).Trim() } else { "" }
New-Item -ItemType Directory -Force saida | Out-Null
@"
[assembly: System.Reflection.AssemblyTitle("Cometa")]
[assembly: System.Reflection.AssemblyProduct("Cometa")]
[assembly: System.Reflection.AssemblyVersion("$Versao.0")]
[assembly: System.Reflection.AssemblyFileVersion("$Versao.0")]
namespace Cometa { static class Build { public const string Version = "$Versao", Repo = "$Repo", Key = "$chave"; } }
"@ | Set-Content -Encoding UTF8 saida\Build.cs
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.Numerics.dll", "/r:System.Security.dll", "/r:System.Web.Extensions.dll", "/r:Microsoft.VisualBasic.dll"
$fontes = @(Get-ChildItem src\*.cs | ForEach-Object { $_.FullName }) + "saida\Build.cs"
& $csc /nologo /codepage:65001 /optimize+ /target:winexe /out:saida\Cometa.exe /win32icon:cometa.ico /win32manifest:app.manifest $refs $fontes
if ($LASTEXITCODE -ne 0) { throw "compilação falhou" }
if ($Teste) {
  & $csc /nologo /codepage:65001 /target:exe /main:Cometa.Visual /out:saida\Visual.exe /win32manifest:app.manifest $refs $fontes ..\test\windows\Visual.cs
  if ($LASTEXITCODE -ne 0) { throw "compilação do teste falhou" }
}
Get-Item saida\Cometa.exe | Select-Object Name, Length
