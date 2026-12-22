# Fixture used by the smoke test for dependency ordering: does nothing except
# leave a marker so a batch that should not have run is visible in the state dir.
$marker = Join-Path $PSScriptRoot 'state\noop.log'
$dir = Split-Path $marker -Parent
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
('{0} noop' -f (Get-Date -Format 'HH:mm:ss')) | Out-File -FilePath $marker -Encoding ascii -Append
exit 0
