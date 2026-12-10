# Shared DER SAN parser and certificate checks. Compatible with Windows PowerShell 5.1.
function Get-LanCertificateThumbprint {
    param([Parameter(Mandatory=$true)][string]$Thumbprint)
    $normalized = $Thumbprint -replace '\s', ''
    if ($normalized -notmatch '^[0-9A-Fa-f]{40}$') { throw 'Certificate thumbprint must be a 40-digit SHA-1 hexadecimal value.' }
    return $normalized.ToUpperInvariant()
}

function Test-LanCertificateRenewalNeeded {
    param([Parameter(Mandatory=$true)][datetime]$ExpiresAt, [datetime]$Now = (Get-Date),
          [ValidateRange(1, 365)][int]$WarningDays = 30)
    return $ExpiresAt.ToUniversalTime() -le $Now.ToUniversalTime().AddDays($WarningDays)
}

function Get-LanSanNames {
    param([Parameter(Mandatory=$true)][byte[]]$RawData)
    $offset = 0
    function Read-DerLength([byte[]]$Bytes, [ref]$Position) {
        if ($Position.Value -ge $Bytes.Length) { throw 'Truncated DER length.' }
        $first = [int]$Bytes[$Position.Value]; $Position.Value++
        if ($first -lt 128) { return $first }
        $count = $first -band 127
        if ($count -eq 0 -or $count -gt 4 -or $Position.Value + $count -gt $Bytes.Length) { throw 'Invalid DER length.' }
        $length = [long]0
        for ($i = 0; $i -lt $count; $i++) { $length = ($length * 256) + $Bytes[$Position.Value]; $Position.Value++ }
        if ($length -lt 128 -or $length -gt [int]::MaxValue) { throw 'Invalid DER length.' }
        return [int]$length
    }
    if ($RawData.Length -lt 2 -or $RawData[$offset++] -ne 0x30) { throw 'SAN must contain a DER sequence.' }
    $length = Read-DerLength $RawData ([ref]$offset)
    if ($offset + $length -ne $RawData.Length) { throw 'Invalid SAN sequence length.' }
    $dns = New-Object 'System.Collections.Generic.List[string]'
    $ips = New-Object 'System.Collections.Generic.List[System.Net.IPAddress]'
    while ($offset -lt $RawData.Length) {
        $tag = $RawData[$offset++]
        $length = Read-DerLength $RawData ([ref]$offset)
        if ($length -gt ($RawData.Length - $offset)) { throw 'Truncated SAN entry.' }
        if ($tag -eq 0x82) {
            if ($length -eq 0) { throw 'Empty DNS SAN.' }
            for ($i = $offset; $i -lt $offset + $length; $i++) { if ($RawData[$i] -gt 127 -or $RawData[$i] -eq 0) { throw 'Invalid DNS SAN encoding.' } }
            $dns.Add([Text.Encoding]::ASCII.GetString($RawData, $offset, $length))
        } elseif ($tag -eq 0x87) {
            if ($length -ne 4 -and $length -ne 16) { throw 'Invalid IP SAN length.' }
            $bytes = New-Object byte[] $length
            [Array]::Copy($RawData, $offset, $bytes, 0, $length)
            $ips.Add([System.Net.IPAddress]::new($bytes))
        }
        $offset += $length
    }
    return [pscustomobject]@{ DnsNames = $dns.ToArray(); IpAddresses = $ips.ToArray() }
}

function Assert-LanCertificate {
    param([Parameter(Mandatory=$true)]$Certificate, [Parameter(Mandatory=$true)][string]$ServerHostname,
          [Parameter(Mandatory=$true)][System.Net.IPAddress]$ServerIp)
    if (-not $Certificate.HasPrivateKey) { throw 'Certificate has no private key.' }
    $now = Get-Date
    if ($Certificate.NotBefore -gt $now -or $Certificate.NotAfter -le $now) { throw 'Certificate is not currently valid.' }
    $eku = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
    if ($eku.Count -ne 1) { throw 'Certificate must have a Server Authentication EKU.' }
    $decodedEku = New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($eku[0], $eku[0].Critical)
    if (-not @($decodedEku.EnhancedKeyUsages | Where-Object { $_.Value -eq '1.3.6.1.5.5.7.3.1' }).Count) { throw 'Certificate must have a Server Authentication EKU.' }
    $san = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' })
    if ($san.Count -ne 1) { throw 'Certificate must contain exactly one SAN extension.' }
    $names = Get-LanSanNames -RawData $san[0].RawData
    if (-not @($names.DnsNames | Where-Object { [string]::Equals($_, $ServerHostname, [StringComparison]::OrdinalIgnoreCase) }).Count) { throw 'Certificate DNS SAN does not match the server hostname.' }
    if (-not @($names.IpAddresses | Where-Object { $_.Equals($ServerIp) }).Count) { throw 'Certificate IP SAN does not match the server IP.' }
}

function Export-LanCertificateSafely {
    param([Parameter(Mandatory=$true)]$Certificate, [Parameter(Mandatory=$true)][string]$Destination)
    $destinationPath = [IO.Path]::GetFullPath($Destination)
    if ([IO.File]::Exists($destinationPath) -or [IO.Directory]::Exists($destinationPath)) {
        throw "Public certificate already exists at $destinationPath. Choose another ExportDir to avoid overwriting it."
    }
    $temporaryPath = Join-Path ([IO.Path]::GetDirectoryName($destinationPath)) ('.gcms-certificate-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        Export-Certificate -Cert $Certificate -FilePath $temporaryPath -ErrorAction Stop | Out-Null
        # File.Move fails if another process created the destination meanwhile.
        [IO.File]::Move($temporaryPath, $destinationPath)
    } finally {
        if ([IO.File]::Exists($temporaryPath)) { [IO.File]::Delete($temporaryPath) }
    }
}
