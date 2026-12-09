# Run after a Release build, from a checkout with the repository SDK on PATH.
[CmdletBinding()]
param([string]$Commit = (git rev-parse HEAD), [switch]$ManifestOnly)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$worker = "$PSScriptRoot/bin/Release/net11.0"
$cmdOutput = "$root/src/GnOuGo.Cmd.Mcp/bin/Release/net11.0"
$suffix = if ([Environment]::OSVersion.Platform -eq 'Win32NT') { '.exe' } else { '' }
$executable = (Resolve-Path "$cmdOutput/GnOuGo.Cmd.Mcp$suffix").Path
$projects = @('GnOuGo.Cmd.Mcp.Tests', 'GnOuGo.Browser.Mcp.Tests')
$files = @("$worker/GnOuGo.Agent.Planning.Benchmark.dll", "$worker/GnOuGo.Agent.Server.dll",
    "$worker/GnOuGo.Flow.Planning.dll", "$worker/GnOuGo.KeyVault.Core.dll", "$cmdOutput/GnOuGo.Cmd.Mcp.dll")
foreach ($project in $projects) {
    $files += "$root/tests/$project/bin/Release/net11.0/$project.dll"
}
foreach ($file in $files) {
    $item = Get-Item -LiteralPath $file
    $version = $item.VersionInfo.ProductVersion
    if (!$version -or !$version.EndsWith("+$Commit", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Expected $Commit in $file, found '$version'. Rebuild the qualification binaries together."
    }
    [pscustomobject]@{ path = $item.FullName; version = $version; sha256 = (Get-FileHash -LiteralPath $file).Hash } | ConvertTo-Json -Compress
}
[pscustomobject]@{ cmdMcpExecutable = $executable; sha256 = (Get-FileHash -LiteralPath $executable).Hash } | ConvertTo-Json -Compress
if ($ManifestOnly) { return }

$prior = $env:GNOU_GO_CMD_MCP_TEST_EXECUTABLE
try {
    $env:GNOU_GO_CMD_MCP_TEST_EXECUTABLE = $executable
    $filters = @('FullyQualifiedName~McpProtocolNegotiationTests',
        'FullyQualifiedName~ClosureIsNotRetriedAndRedirectedReadsStillRequireAllowedHost|FullyQualifiedName~BlankDocumentReloadsOnceAndPublishesOnlyNewGeneration')
    for ($i = 0; $i -lt $projects.Count; $i++) {
        & dotnet test "$root/tests/$($projects[$i])" -c Release --no-build -m:1 --filter $filters[$i]
        if ($LASTEXITCODE -ne 0) { throw "$($projects[$i]) exited with $LASTEXITCODE." }
    }
} finally {
    $env:GNOU_GO_CMD_MCP_TEST_EXECUTABLE = $prior
}
