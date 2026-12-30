#requires -Version 7.4
# 只读现有签名，使用 SDK 的微软签名样本验证严格模式。无需私钥，不更改证书信任。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SignTool,
    [Parameter(Mandatory)][string]$PreviewInstaller,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$PreviewThumbprint
)
$ErrorActionPreference = 'Stop'
$installer = Join-Path $PSScriptRoot '../installer'
. "$installer/ReleaseSigning.ps1"
$check = Join-Path $installer 'Test-Signature.ps1'
$tool = Resolve-LumoraSignTool $SignTool
$trusted = @{ SignTool = $tool; RequireTrusted = $true }
$sample = Get-AuthenticodeSignature -LiteralPath $tool
$preview = Get-AuthenticodeSignature -LiteralPath $PreviewInstaller
if ($preview.SignerCertificate.Subject -ne $preview.SignerCertificate.Issuer -or
    $preview.SignerCertificate.Thumbprint -ne $PreviewThumbprint) { throw '需要提供指定自签名预览安装包。' }

function Assert-LumoraRejection([string]$Case, [string]$Expected, [scriptblock]$Action) {
    try { $null = & $Action } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw }
        Write-Output "通过 · 拒绝$Case"
        return
    }
    throw "未拒绝$Case"
}

& $check -Path $tool -Thumbprint $sample.SignerCertificate.Thumbprint @trusted
& $check -Path $PreviewInstaller -Thumbprint $PreviewThumbprint
Assert-LumoraRejection '正式发行使用预览自签名' '非自签名证书' {
    & $check -Path $PreviewInstaller -Thumbprint $PreviewThumbprint @trusted
}
Assert-LumoraRejection '未明确使用严格模式' 'RequireTrusted' {
    & $check -Path $PreviewInstaller -Thumbprint $PreviewThumbprint -SignTool $tool
}
Assert-LumoraRejection '错误证书指纹' '未识别出指定签名' {
    & $check -Path $tool -Thumbprint $PreviewThumbprint @trusted
}
Assert-LumoraRejection '把其他程序当作签名工具' 'signtool.exe' {
    Resolve-LumoraSignTool "$PSHOME/pwsh.exe"
}
Assert-LumoraRejection '将代码签名证书用于时间戳' '增强密钥用途' {
    Assert-LumoraPublicChain $sample.SignerCertificate '1.3.6.1.5.5.7.3.8' (Get-Date) (Get-LumoraPublicRoots)
}
Assert-LumoraRejection '自签名证书进入公开证书链' '不接受自签名' {
    Assert-LumoraPublicChain $preview.SignerCertificate '1.3.6.1.5.5.7.3.3' (Get-Date) (Get-LumoraPublicRoots)
}
$address = 'https://timestamp.example.test/rfc3161'
if ((Get-LumoraTimestampUrl $address) -cne $address) { throw '合法时间戳地址被更改。' }
foreach ($badUrl in 'file:///local','https://user@timestamp.example.test/',"$($address)?api=1","$address#test",'') {
    Assert-LumoraRejection '非法或携带凭据的时间戳地址' 'RFC 3161' { Get-LumoraTimestampUrl $badUrl }
}

# 在内存中核对时间戳签发人并移除时间戳，不改动 SDK 文件。
$stream = [IO.File]::OpenRead($tool)
$pe = [Reflection.PortableExecutable.PEReader]::new($stream)
try {
    $table = $pe.PEHeaders.PEHeader.CertificateTableDirectory
    $stream.Position = $table.RelativeVirtualAddress
    $bytes = [byte[]]::new($table.Size)
    $stream.ReadExactly($bytes,0,$bytes.Length)
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    $cms.Decode([byte[]]$bytes[8..([BitConverter]::ToUInt32($bytes,0)-1)])
    $time = Get-LumoraTrustedTimestamp $cms $sample.TimeStamperCertificate
    Assert-LumoraRejection '本地有效但未列入公开根列表的证书链' '公开根证书列表' {
        $empty = [Collections.Generic.HashSet[string]]::new()
        Assert-LumoraPublicChain $sample.SignerCertificate '1.3.6.1.5.5.7.3.3' $time.LocalDateTime $empty $cms.Certificates
    }
    Assert-LumoraRejection '时间戳签发者与 Windows 识别结果不一致' '时间戳签发者检查' {
        Get-LumoraTrustedTimestamp $cms $preview.SignerCertificate
    }
    $signer = $cms.SignerInfos[0]
    $timestamp = $signer.UnsignedAttributes | Where-Object { $_.Oid.Value -eq '1.3.6.1.4.1.311.3.3.1' }
    $signer.RemoveUnsignedAttribute($timestamp.Values[0])
    Assert-LumoraRejection '缺少 RFC 3161 时间戳' '必须包含一个' {
        Get-LumoraTrustedTimestamp $cms $sample.TimeStamperCertificate
    }
} finally { $pe.Dispose(); $stream.Dispose() }

# 仅更改测试用副本中的一个字节，验签后移除该副本。
$copy = Join-Path ([IO.Path]::GetTempPath()) ("lumora-verification-$([guid]::NewGuid().ToString('N')).exe")
[IO.File]::Copy($tool,$copy)
try {
    $edit = [IO.File]::Open($copy,'Open','ReadWrite')
    try {
        $edit.Position = 4096
        $value = $edit.ReadByte()
        $edit.Position--
        $edit.WriteByte($value -bxor 1)
    } finally { $edit.Dispose() }
    Assert-LumoraRejection '签名后的内容变更' 'Windows 未识别|正式签名必须|摘要不一致' {
        & $check -Path $copy -Thumbprint $sample.SignerCertificate.Thumbprint @trusted
    }
} finally { Remove-Item -LiteralPath $copy }
Write-Output '签名回归全部通过'
