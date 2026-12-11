param(
    [ValidateSet('Codex', 'Antigravity')]
    [string]$Client = 'Codex'
)

$ErrorActionPreference = 'Stop'
$server = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'server\main.py')).Path
$launcher = (Get-Command py.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$arguments = @('-3', $server)

if ($Client -eq 'Antigravity') {
    [ordered]@{
        mcpServers = [ordered]@{
            'revit-modeler' = [ordered]@{
                command = $launcher
                args = $arguments
                timeoutSeconds = 65
            }
        }
    } | ConvertTo-Json -Depth 5
    return
}

$commandLiteral = ConvertTo-Json -InputObject $launcher -Compress
$argsLiteral = ConvertTo-Json -InputObject $arguments -Compress
'[mcp_servers.revit_modeler]'
"command = $commandLiteral"
"args = $argsLiteral"
'tool_timeout_sec = 65'
