$ErrorActionPreference = 'Stop'
Get-Command go -ErrorAction Stop | Out-Null
$frontendUrl = if ($env:FRONTEND_DEVSERVER_URL) { $env:FRONTEND_DEVSERVER_URL.TrimEnd('/') + '/' } else { 'http://127.0.0.1:5273/' }
try {
    Invoke-WebRequest -Uri $frontendUrl -UseBasicParsing -TimeoutSec 3 | Out-Null
} catch {
    throw "Vite is not responding on $frontendUrl. Start the existing Flow Pilot development stack first."
}
Push-Location -LiteralPath $PSScriptRoot
try {
    go run -mod=readonly .
    if ($LASTEXITCODE -ne 0) { throw "Flow Pilot desktop host exited with code $LASTEXITCODE." }
} finally {
    Pop-Location
}
