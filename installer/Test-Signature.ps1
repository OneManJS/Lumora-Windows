#requires -Version 7.4
# 验证本构建使用的单一 Authenticode 签名。只核对指定证书，不向系统添加信任。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
    [switch]$RequireTrusted,
    [string]$SignTool
)
$ErrorActionPreference = 'Stop'
if ($SignTool -and !$RequireTrusted) { throw '使用 SignTool 验收时请指定 -RequireTrusted。' }
$file = (Resolve-Path -LiteralPath $Path).Path
$signature = Get-AuthenticodeSignature -LiteralPath $file
if ($signature.SignatureType -ne 'Authenticode' -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint) {
    throw "Windows 未识别出指定签名 $file"
}
$certificate = $signature.SignerCertificate
$now = Get-Date
if ($RequireTrusted) {
    if ($signature.Status -ne 'Valid' -or $certificate.Subject -eq $certificate.Issuer) {
        throw "正式签名必须由 Windows 信任的非自签名证书签署。当前状态 $($signature.Status)"
    }
    . "$PSScriptRoot/ReleaseSigning.ps1"
    $tool = Resolve-LumoraSignTool $SignTool
} elseif ($now -lt $certificate.NotBefore -or $now -gt $certificate.NotAfter) {
    throw '签名证书当前不在有效期内。'
} elseif ($signature.Status -ne 'Valid') {
    # Windows 对没有受信根的本地自签名返回 UnknownError，单独核实链状态。
    $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
    try {
        $chain.ChainPolicy.RevocationMode = 'NoCheck'
        $null = $chain.Build($certificate)
        if ($certificate.Subject -ne $certificate.Issuer -or $chain.ChainStatus.Count -ne 1 -or
            $chain.ChainStatus[0].Status -ne 'UntrustedRoot' -or $signature.Status -notin 'UnknownError','NotTrusted') {
            throw "Windows 签名检查异常 $($signature.StatusMessage)"
        }
    } finally { $chain.Dispose() }
}
# Windows 可能先报告根证书不受信任，仍须独立确认 CMS 签名和实际文件内容。
$stream = [IO.File]::OpenRead($file)
$pe = [Reflection.PortableExecutable.PEReader]::new($stream, [Reflection.PortableExecutable.PEStreamOptions]::LeaveOpen)
$hash = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
try {
    $headers = $pe.PEHeaders
    $certTable = $headers.PEHeader.CertificateTableDirectory
    $start = $certTable.RelativeVirtualAddress
    if ($start -le 0 -or $certTable.Size -lt 16 -or $certTable.Size -gt 1MB -or
        $start + $certTable.Size -ne $stream.Length) { throw 'PE 签名表不在文件尾部或长度异常。' }
    $stream.Position = $start
    $winCert = [byte[]]::new($certTable.Size)
    $stream.ReadExactly($winCert,0,$winCert.Length)
    $length = [BitConverter]::ToUInt32($winCert,0)
    if ($length -gt $winCert.Length -or $length -lt $winCert.Length - 7 -or
        [BitConverter]::ToUInt16($winCert,6) -ne 2) { throw '签名表并非单一 PKCS#7 记录。' }
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    $cms.Decode([byte[]]$winCert[8..($length-1)])
    $cms.CheckSignature($true)
    if ($cms.SignerInfos.Count -ne 1 -or $cms.SignerInfos[0].Certificate.Thumbprint -ne $Thumbprint -or
        $cms.SignerInfos[0].DigestAlgorithm.Value -ne '2.16.840.1.101.3.4.2.1' -or
        $cms.ContentInfo.ContentType.Value -ne '1.3.6.1.4.1.311.2.1.4') { throw '签名者或签名内容类型不符。' }
    $reader = [System.Formats.Asn1.AsnReader]::new($cms.ContentInfo.Content,'BER')
    $indirect = $reader.ReadSequence()
    $null = $indirect.ReadEncodedValue()
    $digest = $indirect.ReadSequence()
    if ($digest.ReadSequence().ReadObjectIdentifier() -ne '2.16.840.1.101.3.4.2.1') { throw '签名未使用 SHA-256 摘要。' }
    $expected = [Convert]::ToHexString($digest.ReadOctetString())
    # 仅适用于本项目链接器和 NSIS 生成的连续 PE。依照 PE 规范跳过校验和、证书目录项和证书表。
    $checksum = $headers.PEHeaderStartOffset + 64
    $directory = $headers.PEHeaderStartOffset + $(if ($headers.PEHeader.Magic -eq 'PE32Plus') { 144 } else { 128 })
    $buffer = [byte[]]::new(1MB)
    $stream.Position = 0
    foreach ($end in $checksum,$directory,$start) {
        if ($end -lt $stream.Position) { throw 'PE 摘要范围不合法。' }
        while ($stream.Position -lt $end) {
            $count = [int][math]::Min([long]$buffer.Length, $end - $stream.Position)
            $stream.ReadExactly($buffer,0,$count)
            $hash.AppendData($buffer,0,$count)
        }
        if ($end -eq $checksum) { $stream.Position += 4 }
        if ($end -eq $directory) { $stream.Position += 8 }
    }
    if ([Convert]::ToHexString($hash.GetHashAndReset()) -cne $expected) { throw "文件与已签署摘要不一致 $file" }
    if ($RequireTrusted) {
        $time = Get-LumoraTrustedTimestamp $cms $signature.TimeStamperCertificate
        & $tool verify /q /pa /all /tw $file
        if ($LASTEXITCODE -ne 0) { throw "SignTool 验签未通过或包含警告，退出码 $LASTEXITCODE" }
        Write-Output "公开根证书链和 RFC 3161 时间戳通过 · $($time.ToString('O')) · $($certificate.Subject)"
    }
} finally {
    $hash.Dispose()
    $pe.Dispose()
    $stream.Dispose()
}
$trust = if ($signature.Status -eq 'Valid') { 'Windows 信任' } else { '自签名，Windows 未信任根证书' }
Write-Output "签名和 SHA-256 文件摘要通过 · $trust · $([IO.Path]::GetFileName($file)) · $Thumbprint"
