# Recette isolée sur runner GitHub Windows ; aucun établissement réel.
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS -or -not $env:RUNNER_TEMP) {
    throw 'Ce test est réservé aux runners CI isolés.'
}
$dir = (Resolve-Path artifacts/SCOLIA).Path
$clientExe = Join-Path $dir 'SCOLIA.exe'
$serverExe = Join-Path $dir 'SCOLIA-Serveur.exe'
$settings = Join-Path $dir 'appsettings.json'
$port = 5080
if (Test-Path $settings) {
    $configured = (Get-Content $settings -Raw | ConvertFrom-Json).Scolia.Reseau.Port
    if ($configured -gt 0) { $port = [int]$configured }
}
$profile = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'SCOLIA'
$connection = Join-Path $profile 'connexion.json'
if ((Test-Path $profile) -or (Get-Service -Name SCOLIA -ErrorAction SilentlyContinue) -or
    (Get-Process -Name 'SCOLIA','SCOLIA-Serveur' -ErrorAction SilentlyContinue)) {
    throw 'Runner non vierge : ne pas toucher à une installation existante.'
}
if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
    throw "Port local $port déjà occupé avant le test."
}
$data = Join-Path $env:RUNNER_TEMP ("scolia-startup-" + [Guid]::NewGuid().ToString('N'))
$env:Scolia__Stockage__DataDirectory = $data
$env:Scolia__Licence__AutomaticRegistration = 'false'
$env:Scolia__OuvrirNavigateur = 'false'
$env:Scolia__Icone = 'false'
New-Item -ItemType Directory -Path $profile | Out-Null
$client = $null
try {
    # Simule le poste principal sélectionné, sans passer par une annonce réseau.
    '{"Mode":"local","LanPromptDone":true}' | Set-Content -Path $connection -Encoding utf8NoBOM
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $client = Start-Process -FilePath $clientExe -WorkingDirectory $dir -PassThru
    $windowMs = $null
    $serverMs = $null
    while ($watch.Elapsed.TotalSeconds -lt 55) {
        $client.Refresh()
        if ($client.HasExited) { throw "Le client a quitté : $($client.ExitCode)" }
        if ($null -eq $windowMs -and $client.MainWindowHandle -ne [IntPtr]::Zero) {
            $windowMs = $watch.ElapsedMilliseconds
        }
        if ($null -eq $serverMs) {
            try {
                $response = Invoke-WebRequest -Uri "http://localhost:$port/api/sante" -TimeoutSec 2 -UseBasicParsing
                if ($response.StatusCode -eq 200) { $serverMs = $watch.ElapsedMilliseconds }
            } catch { }
        }
        if ($null -ne $windowMs -and $null -ne $serverMs) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($null -eq $windowMs) { throw 'Aucune fenêtre Windows détectée.' }
    if ($null -eq $serverMs) { throw 'Le serveur lancé par le client ne répond pas.' }
    $servers = @(Get-Process -Name 'SCOLIA-Serveur' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $serverExe })
    if ($servers.Count -ne 1) { throw "Nombre de serveurs lancés : $($servers.Count), attendu : 1." }
    $installation = Invoke-RestMethod -Uri "http://localhost:$port/api/installation" -TimeoutSec 5
    if ($null -eq $installation.isConfigured -or $installation.isConfigured -ne $false) { throw 'État initial de la configuration inattendu.' }
    Write-Host "Fenêtre visible : ${windowMs} ms ; API prête : ${serverMs} ms. Configuration fictive disponible."
} finally {
    if ($null -ne $client) {
        Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
        $client.Dispose()
    }
    Get-Process -Name 'SCOLIA-Serveur' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $serverExe } |
        Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $connection -Force -ErrorAction SilentlyContinue
}
