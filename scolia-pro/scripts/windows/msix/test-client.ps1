param(
    [Parameter(Mandatory)][string]$SignTool,
    [Parameter(Mandatory)][string]$InitialPackage,
    [Parameter(Mandatory)][string]$UpdatePackage,
    [Parameter(Mandatory)][string]$PackageName,
    [Parameter(Mandatory)][string]$Publisher,
    [Parameter(Mandatory)][version]$InitialVersion,
    [Parameter(Mandatory)][version]$UpdateVersion,
    [Parameter(Mandatory)][string]$WorkDirectory
)
$ErrorActionPreference = 'Stop'

# L'activation par AUMID reproduit le lancement depuis le menu Démarrer.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

[ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IApplicationActivationManager
{
    void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
        [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out int processId);
}

public static class ScoliaPackageActivation
{
    public static int Start(string appId)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"));
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
        try
        {
            manager.ActivateApplication(appId, null, 0, out int processId);
            return processId;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }
}
'@

$server = $null
$certificate = $null
$trustedCertificate = $null
$cer = Join-Path $WorkDirectory 'SCOLIA-Pro-Validation.cer'
$ready = Join-Path $WorkDirectory 'server-port.txt'
$requests = Join-Path $WorkDirectory 'server-requests.log'
$serverErrors = Join-Path $WorkDirectory 'server-errors.log'

function Test-InstalledClient($package, [version]$version, [int]$previousRequests) {
    if ($package.Version -ne $version.ToString()) {
        throw "Version installée inattendue : $($package.Version), attendu $version"
    }
    if (Test-Path (Join-Path $package.InstallLocation 'SCOLIA-Serveur.exe')) {
        throw 'Le package client contient le serveur.'
    }
    $processId = [ScoliaPackageActivation]::Start("$($package.PackageFamilyName)!ScoliaPro")
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(45)
        do {
            $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
            if (-not $process) { throw "Le client MSIX $version s'est arrêté au démarrage." }
            $hits = @(Select-String -Path $requests -Pattern 'Configuration demandee' -SimpleMatch).Count
            if ($hits -gt $previousRequests -and $process.MainWindowHandle -ne 0) {
                Write-Host "Client MSIX $version ouvert, connecté au serveur HTTP de validation."
                return $hits
            }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Le client MSIX $version n'a pas affiché sa fenêtre et vérifié la configuration du serveur."
    } finally {
        Stop-Process -Id $processId -Force -ErrorAction SilentlyContinue
    }
}

try {
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Publisher -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddDays(30)
    Export-Certificate -Cert $certificate -FilePath $cer | Out-Null
    $trustedCertificate = Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople'
    foreach ($msix in $InitialPackage, $UpdatePackage) {
        & $SignTool sign /s My /sha1 $certificate.Thumbprint /fd SHA256 $msix
        if ($LASTEXITCODE -ne 0) { throw "Signature de validation impossible : $msix" }
        & $SignTool verify /pa $msix
        if ($LASTEXITCODE -ne 0) { throw "Signature de validation invalide : $msix" }
    }

    $serverScript = Join-Path $PSScriptRoot 'test-server.py'
    $serverParams = @{
        ArgumentList = ('"{0}" "{1}"' -f $serverScript, $ready)
        RedirectStandardOutput = $requests
        RedirectStandardError = $serverErrors
        PassThru = $true
    }
    $server = Start-Process python @serverParams
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (-not (Test-Path $ready) -and [DateTime]::UtcNow -lt $deadline -and -not $server.HasExited) {
        Start-Sleep -Milliseconds 200
    }
    if (-not (Test-Path $ready)) { throw 'Le serveur de validation ne démarre pas.' }

    Add-AppxPackage -Path $InitialPackage
    $initial = Get-AppxPackage -Name $PackageName
    if (-not $initial) { throw 'Le premier package est absent.' }
    $settings = Join-Path $env:LOCALAPPDATA "Packages/$($initial.PackageFamilyName)/LocalState/SCOLIA"
    New-Item -ItemType Directory -Force $settings | Out-Null
    $port = Get-Content -Raw $ready
    $connection = Join-Path $settings 'connexion.json'
    @{ Mode = 'distant'; Url = "http://127.0.0.1:$port/"; School = 'SCOLIA MSIX Validation' } |
        ConvertTo-Json | Set-Content -Encoding utf8 $connection
    $hash = (Get-FileHash $connection).Hash
    $initialRequests = Test-InstalledClient $initial $InitialVersion 0

    Add-AppxPackage -Path $UpdatePackage -ForceApplicationShutdown
    $updated = Get-AppxPackage -Name $PackageName
    if (-not $updated -or $updated.PackageFamilyName -ne $initial.PackageFamilyName) { throw 'Le package a changé de famille.' }
    if ((Get-FileHash $connection).Hash -ne $hash) { throw 'La connexion mémorisée a changé pendant la mise à jour.' }
    $null = Test-InstalledClient $updated $UpdateVersion $initialRequests
} finally {
    foreach ($log in $requests, $serverErrors) {
        if (Test-Path $log) { Get-Content $log }
    }
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force }
    Get-AppxPackage -Name $PackageName | Remove-AppxPackage
    if ($trustedCertificate) { Remove-Item -LiteralPath "Cert:\LocalMachine\TrustedPeople\$($trustedCertificate.Thumbprint)" }
    if ($certificate) { Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" }
}
