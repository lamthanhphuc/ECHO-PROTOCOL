param(
    [int]$TunnelPort = 55222,
    [string]$BackupRoot = 'D:\Bin\ECHO_Backups\Production',
    [switch]$Watch
)

$ErrorActionPreference = 'Stop'
$check = (Get-Content -Raw -LiteralPath "$PSScriptRoot/check-defense-readonly.sh").Replace("`r", "")
do {
    Get-Date -Format o
    $latest = Get-ChildItem -Directory -LiteralPath $BackupRoot |
        Where-Object Name -Match '^\d{8}T\d{6}Z$' | Sort-Object Name -Descending | Select-Object -First 1
    $backupOK = $false
    try {
        $dir = $latest.FullName
        $manifest = Get-Content -Raw -LiteralPath "$dir/manifest.json" | ConvertFrom-Json
        $age = [DateTimeOffset]::UtcNow - [DateTimeOffset]$manifest.start
        $backupOK = $manifest.restore.postgres -and $manifest.restore.mongo -and
            $manifest.snapshot.values[0] -eq 'completed' -and $age.TotalHours -ge 0 -and $age.TotalHours -lt 24
        foreach ($name in 'postgres.dump.aes','mongo.archive.gz.aes','config.tar.gz.aes','integrity.json.aes','key.dpapi') {
            $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath "$dir/$name").Hash
            if ($manifest.sha256.$name -ne $actual) { $backupOK = $false }
        }
    } catch { $backupOK = $false }
    if ($backupOK) { 'BACKUP_OK' } else { Write-Warning 'Check backup age, hashes, snapshot and restore status' }
    $check | rtk proxy ssh -T -p $TunnelPort -o HostKeyAlias=3.1.238.6 -o StrictHostKeyChecking=yes -o UpdateHostKeys=no -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=10 -i "$HOME/.ssh/echo-protocol-ec2-key.pem" ubuntu@127.0.0.1 "tr -d '\r' | timeout 50 bash -s -- --health"
    $rc = $LASTEXITCODE
    if ($rc -ne 0) { Write-Warning "EC2 health check returned $rc" }
    if ($Watch) { Start-Sleep -Seconds 300 }
} while ($Watch)
if ($rc -ne 0) { exit $rc }
if (!$backupOK) { exit 3 }
