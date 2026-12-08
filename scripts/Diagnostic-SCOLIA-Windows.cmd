@echo off
setlocal
set "SCOLIA_DIAG_SOURCE=%~f0"
if /i "%~1"=="--no-open" set "SCOLIA_DIAG_NO_OPEN=1"
powershell.exe -NoProfile -Command "$source = Get-Content -LiteralPath $env:SCOLIA_DIAG_SOURCE -Raw; $marker = '# Debut du diagnostic PowerShell'; & ([scriptblock]::Create($source.Substring($source.LastIndexOf($marker))))"
exit /b %ERRORLEVEL%
# Debut du diagnostic PowerShell

$installation = Join-Path $env:LOCALAPPDATA 'Programs\SCOLIA Pro'
$report = Join-Path $env:TEMP 'Diagnostic-SCOLIA-Pro.txt'
$data = Join-Path $installation 'donnees'
$configPath = Join-Path $installation 'appsettings.json'
$port = 5080
$scheme = 'http'

& {
    "Diagnostic SCOLIA Pro - $(Get-Date)"
    "Dossier d'installation : $installation"

    ""
    '=== Version de Windows ==='
    Get-CimInstance Win32_OperatingSystem |
        Format-List Caption, Version, BuildNumber, OSArchitecture | Out-String

    '=== Fichiers et processus SCOLIA ==='
    foreach ($name in 'SCOLIA.exe', 'SCOLIA-Serveur.exe') {
        $path = Join-Path $installation $name
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $file = Get-Item -LiteralPath $path
            "{0}, version {1}, {2} octets" -f $name, $file.VersionInfo.FileVersion, $file.Length
        } else {
            "Fichier absent : $name"
        }
    }

    $processes = @(Get-Process -Name SCOLIA, SCOLIA-Serveur -ErrorAction SilentlyContinue)
    if ($processes.Count) {
        $processes | Format-Table ProcessName, Id, StartTime -AutoSize | Out-String
    } else {
        'Aucun processus SCOLIA en cours.'
    }

    if (Test-Path -LiteralPath $configPath -PathType Leaf) {
        try {
            $config = (Get-Content -LiteralPath $configPath -Raw -Encoding utf8 | ConvertFrom-Json).Scolia
            if ($config.Reseau.Port) { $port = [int]$config.Reseau.Port }
            if ($config.Reseau.Https.Actif) { $scheme = 'https' }
            if ($config.Stockage.DataDirectory) {
                $path = [Environment]::ExpandEnvironmentVariables($config.Stockage.DataDirectory)
                if ([IO.Path]::IsPathRooted($path)) { $data = $path }
            }
        } catch {
            "Configuration illisible : $($_.Exception.Message)"
        }
    }

    ""
    '=== Reponse du serveur local ==='
    $url = '{0}://localhost:{1}/api/sante' -f $scheme, $port
    $url
    try {
        $reply = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 4 -ErrorAction Stop
        "HTTP $($reply.StatusCode)"
        $reply.Content
    } catch {
        $_.Exception.Message
    }

    $listeners = @(Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue)
    if ($listeners.Count) {
        $processColumn = @{Name='Processus'; Expression={
            (Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName
        }}
        $listeners | Format-Table LocalAddress, LocalPort, OwningProcess, $processColumn -AutoSize | Out-String
    } else {
        "Aucun processus a l'ecoute sur le port $port."
    }

    ""
    '=== Dernier journal SCOLIA ==='
    $logFolder = Join-Path $data 'journaux'
    $latest = Get-ChildItem -LiteralPath $logFolder -Filter '*.log' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latest) {
        $latest.Name
        Get-Content -LiteralPath $latest.FullName -Tail 20 -Encoding utf8
    } else {
        'Aucun journal dans le dossier de donnees configure.'
    }

    ""
    '=== Erreurs signalees par Windows pendant les 30 dernieres minutes ==='
    $events = @{LogName='Application'; StartTime=(Get-Date).AddMinutes(-30); ProviderName=@('.NET Runtime','Application Error')}
    Get-WinEvent -FilterHashtable $events -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -match 'SCOLIA(?:-Serveur)?[.]exe' } |
        Select-Object -First 3 TimeCreated, ProviderName, Message | Format-List | Out-String
} | Out-File -LiteralPath $report -Encoding utf8

if ($env:SCOLIA_DIAG_NO_OPEN -ne '1') {
    Start-Process notepad.exe -ArgumentList ('"{0}"' -f $report)
}
