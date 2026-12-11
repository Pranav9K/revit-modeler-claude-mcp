param(
    [string]$RevitDir = "$env:ProgramFiles\Autodesk\Revit 2024",
    [switch]$Install,
    [string]$AddinsDir = "$env:APPDATA\Autodesk\Revit\Addins\2024"
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outDir = Join-Path $PSScriptRoot 'build'
$dll = Join-Path $outDir 'RevitModeler.dll'
$references = @('RevitAPI.dll', 'RevitAPIUI.dll') | ForEach-Object {
    $path = Join-Path $RevitDir $_
    if (!(Test-Path -LiteralPath $path)) { throw "Missing Revit 2024 assembly: $path" }
    "/reference:$path"
}
$sources = (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'addin') -Filter '*.cs').FullName
New-Item -Path $outDir -ItemType Directory -Force | Out-Null
& $compiler /nologo /target:library /platform:x64 /optimize+ "/out:$dll" /reference:System.Web.Extensions.dll @references @sources
if ($LASTEXITCODE -ne 0) { throw 'Add-in compilation failed.' }
Write-Output "Built $dll"
if ($Install) {
    $destination = Join-Path $AddinsDir 'ClaudeRevitModeler'
    New-Item -Path $destination -ItemType Directory -Force | Out-Null
    Copy-Item -LiteralPath $dll -Destination $destination -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'addin\RevitModeler.addin') -Destination $AddinsDir -Force
    Write-Output "Installed Claude Revit Modeler in $AddinsDir. Start or restart Revit 2024."
}
