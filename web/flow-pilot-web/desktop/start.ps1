$ErrorActionPreference = 'Stop'
Get-Command go -ErrorAction Stop | Out-Null
try {
    Invoke-WebRequest -Uri 'http://127.0.0.1:5173/' -UseBasicParsing -TimeoutSec 3 | Out-Null
} catch {
    throw 'Vite is not responding on 127.0.0.1:5173. Start the existing Flow Pilot development stack first.'
}
Push-Location -LiteralPath $PSScriptRoot
try {
    go run -mod=readonly .
    if ($LASTEXITCODE -ne 0) { throw "Flow Pilot desktop host exited with code $LASTEXITCODE." }
} finally {
    Pop-Location
}
