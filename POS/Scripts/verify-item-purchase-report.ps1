param([string]$OutputDirectory = (Join-Path $env:TEMP 'POS-ItemPurchaseReport'))
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$binDirectory = Join-Path $projectRoot 'bin'
$verificationExe = Join-Path $binDirectory 'VerifyItemPurchaseReport.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /target:exe "/out:$verificationExe" /reference:System.Web.dll "/reference:$binDirectory/System.Web.Mvc.dll" "/reference:$binDirectory/POS.dll" "/reference:$binDirectory/Microsoft.ReportViewer.Common.dll" "/reference:$binDirectory/Microsoft.ReportViewer.WebForms.dll" (Join-Path $PSScriptRoot 'VerifyItemPurchaseReport.cs')
if ($LASTEXITCODE -ne 0) { throw 'Verification compilation failed.' }
$webConfig = [xml](Get-Content (Join-Path $projectRoot 'Web.config') -Raw)
$exeConfig = [xml]'<configuration />'
[void]$exeConfig.DocumentElement.AppendChild($exeConfig.ImportNode($webConfig.configuration.runtime, $true))
[void]$exeConfig.DocumentElement.AppendChild($exeConfig.ImportNode($webConfig.configuration.connectionStrings, $true))
$exeConfig.Save("$verificationExe.config")
& $verificationExe $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw 'Item purchase report verification failed.' }
