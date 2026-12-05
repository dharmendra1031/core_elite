param([string]$OutputDirectory = (Join-Path $env:TEMP 'POS-ItemSellingReports'))
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$binDirectory = Join-Path $projectRoot 'bin'
$verificationExe = Join-Path $binDirectory 'VerifyItemSellingReports.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /target:exe "/out:$verificationExe" /reference:System.Web.dll "/reference:$binDirectory/System.Web.Mvc.dll" "/reference:$binDirectory/POS.dll" "/reference:$binDirectory/Microsoft.ReportViewer.Common.dll" "/reference:$binDirectory/Microsoft.ReportViewer.WebForms.dll" (Join-Path $PSScriptRoot 'VerifyItemSellingReports.cs')
if ($LASTEXITCODE -ne 0) { throw 'Verification harness compilation failed.' }
# Use the same runtime redirects as the web application, including SqlServer.Types.
$webConfig = [xml](Get-Content (Join-Path $projectRoot 'Web.config') -Raw)
$exeConfig = [xml]'<configuration />'
[void]$exeConfig.DocumentElement.AppendChild($exeConfig.ImportNode($webConfig.configuration.runtime, $true))
[void]$exeConfig.DocumentElement.AppendChild($exeConfig.ImportNode($webConfig.configuration.connectionStrings, $true))
$exeConfig.Save("$verificationExe.config")
& $verificationExe $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw 'Item selling report integration verification failed.' }
