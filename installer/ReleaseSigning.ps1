#requires -Version 7.4
# 供打包、签名和独立验收脚本共用。只读 Windows 证书和根列表，绝不导入证书。
using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates

function Resolve-LumoraSignTool([string]$Path) {
    if (!$Path) { throw '请指定 Windows SDK 的 signtool.exe 路径。' }
    $tool = Get-Item -LiteralPath $Path -ErrorAction Stop
    if ($tool.Name -ne 'signtool.exe') { throw '指定的文件不是 signtool.exe。' }
    foreach ($name in 'signtool.exe','mssign32.dll','wintrust.dll') {
        $file = Join-Path $tool.DirectoryName $name
        if ($name -ne 'signtool.exe' -and !(Test-Path -LiteralPath $file)) { continue }
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -ne 'Valid' -or
            $signature.SignerCertificate.GetNameInfo('SimpleName',$false) -ne 'Microsoft Corporation' -or
            (Get-Item -LiteralPath $file).VersionInfo.OriginalFilename -ne $name) {
            throw "Windows SDK 签名工具组件未通过微软签名和原始文件名检查 $name"
        }
    }
    return $tool.FullName
}

function Get-LumoraTimestampUrl([string]$Server) {
    $uri = $null
    if (![uri]::TryCreate($Server,'Absolute',[ref]$uri) -or $uri.Scheme -notin 'http','https' -or
        !$uri.Host -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $Server -match '[\s"\\]') {
        throw '请使用签发机构提供的 RFC 3161 HTTP(S) 时间戳地址，不能包含账号、密码、查询参数或片段。'
    }
    return $uri.AbsoluteUri
}

function Get-LumoraPublicRoots {
    # 本机受信任根可能包含公司内部 CA。只接受也在微软已签署的 AuthRoot 列表中的根。
    $cache = 'HKLM:\SOFTWARE\Microsoft\SystemCertificates\AuthRoot\AutoUpdate'
    $encoded = Get-ItemPropertyValue -LiteralPath $cache -Name EncodedCtl -ErrorAction SilentlyContinue
    if (!$encoded) { throw '本机没有 Windows 公开根证书列表，请先检查 Windows 根证书自动更新。' }
    $cms = [Pkcs.SignedCms]::new()
    $cms.Decode($encoded)
    $cms.CheckSignature($false)
    $usage = '1.3.6.1.4.1.311.10.3.9'
    $publisher = $cms.SignerInfos[0].Certificate
    if ($cms.ContentInfo.ContentType.Value -ne '1.3.6.1.4.1.311.10.1' -or $cms.SignerInfos.Count -ne 1 -or
        $publisher.GetNameInfo('SimpleName',$false) -ne 'Microsoft Certificate Trust List Publisher' -or
        $publisher.Extensions['2.5.29.37'].EnhancedKeyUsages.Value -notcontains $usage) {
        throw 'Windows 公开根证书列表的签名者或用途不符。'
    }

    # 按 CTL_INFO 读取列表项的 SubjectIdentifier。这里的 SHA-1 仅用来匹配 Windows 根证书指纹。
    $ctl = ([System.Formats.Asn1.AsnReader]::new($cms.ContentInfo.Content,'BER')).ReadSequence()
    if ($ctl.PeekTag().TagValue -eq 2) { $null = $ctl.ReadInteger() }
    if ($ctl.ReadSequence().ReadObjectIdentifier() -ne $usage) { throw '本机根证书列表用途不符。' }
    if ($ctl.PeekTag().TagValue -eq 4) { $null = $ctl.ReadOctetString() }
    if ($ctl.PeekTag().TagValue -eq 2) { $null = $ctl.ReadInteger() }
    if ($ctl.PeekTag().TagValue -notin 23,24) { throw '本机根证书列表缺少签发时间。' }
    $null = $ctl.ReadEncodedValue()
    if ($ctl.PeekTag().TagValue -in 23,24) { $null = $ctl.ReadEncodedValue() }
    if ($ctl.ReadSequence().ReadObjectIdentifier() -ne '1.3.14.3.2.26') { throw '本机根证书指纹格式不支持。' }
    $entries = $ctl.ReadSequence()
    $roots = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    while ($entries.HasData) {
        $null = $roots.Add([Convert]::ToHexString($entries.ReadSequence().ReadOctetString()))
    }
    return ,$roots
}

function Assert-LumoraPublicChain {
    param(
        [X509Certificate2]$Certificate, [string]$Usage, [datetime]$At,
        [Collections.Generic.HashSet[string]]$Roots, [X509Certificate2Collection]$Extra
    )
    if ($Certificate.Subject -eq $Certificate.Issuer) { throw '正式签名不接受自签名证书。' }
    if ($Certificate.Extensions['2.5.29.37'].EnhancedKeyUsages.Value -notcontains $Usage) {
        throw "证书缺少指定的增强密钥用途 $Usage"
    }
    $chain = [X509Chain]::new()
    try {
        $policy = $chain.ChainPolicy
        $policy.RevocationMode = 'Online'
        $policy.RevocationFlag = 'ExcludeRoot'
        $policy.UrlRetrievalTimeout = [timespan]::FromSeconds(20)
        $policy.VerificationTime = $At
        $null = $policy.ApplicationPolicy.Add([Oid]::new($Usage))
        if ($Extra) { $policy.ExtraStore.AddRange($Extra) }
        if (!$chain.Build($Certificate)) {
            throw "证书链或吊销状态校验失败 $($chain.ChainStatus.Status -join ', ') · $($Certificate.Subject)"
        }
        $root = $chain.ChainElements[-1].Certificate
        if (!$Roots.Contains($root.Thumbprint)) { throw "证书链未落在 Windows 公开根证书列表中 $($root.Subject)" }
    } finally { $chain.Dispose() }
}

function Get-LumoraSigningCertificate {
    param(
        [ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
        [ValidateSet('CurrentUser','LocalMachine')][string]$Store = 'CurrentUser',
        [switch]$Release
    )
    $cert = Get-Item -LiteralPath "Cert:\$Store\My\$Thumbprint" -ErrorAction SilentlyContinue
    if (!$cert -or !$cert.HasPrivateKey -or $cert.Extensions['2.5.29.37'].EnhancedKeyUsages.Value -notcontains '1.3.6.1.5.5.7.3.3') {
        throw "在 $Store\My 中找不到指定的带私钥代码签名证书。"
    }
    $now = Get-Date
    if ($now -lt $cert.NotBefore -or $now -gt $cert.NotAfter) { throw '签名证书当前不在有效期内。' }
    if ($Release) {
        if ($cert.Subject -eq $cert.Issuer) { throw '正式签名不接受自签名证书。' }
        Assert-LumoraPublicChain -Certificate $cert -Usage '1.3.6.1.5.5.7.3.3' -At $now -Roots (Get-LumoraPublicRoots)
    } elseif ($cert.Subject -ne $cert.Issuer) {
        throw '预览模式仅允许自签名证书。公开签发的证书请使用 -Release 并配置时间戳。'
    }
    return $cert
}

function Get-LumoraTrustedTimestamp([Pkcs.SignedCms]$Cms, [X509Certificate2]$ExpectedTsa) {
    $signer = $Cms.SignerInfos[0]
    $attributes = @($signer.UnsignedAttributes | Where-Object { $_.Oid.Value -eq '1.3.6.1.4.1.311.3.3.1' })
    if (!$ExpectedTsa -or $attributes.Count -ne 1 -or $attributes[0].Values.Count -ne 1) {
        throw '正式签名必须包含一个 Windows 识别的 RFC 3161 时间戳。'
    }
    $raw = $attributes[0].Values[0].RawData
    $token = $null
    $bytesRead = 0
    $tsa = $null
    if (![Pkcs.Rfc3161TimestampToken]::TryDecode([ReadOnlyMemory[byte]]::new($raw),[ref]$token,[ref]$bytesRead) -or
        $bytesRead -ne $raw.Length -or $token.TokenInfo.HashAlgorithmId.Value -ne '2.16.840.1.101.3.4.2.1' -or
        !$token.VerifySignatureForSignerInfo($signer,[ref]$tsa,$Cms.Certificates) -or
        $tsa.Thumbprint -ne $ExpectedTsa.Thumbprint) {
        throw 'RFC 3161 时间戳未通过 SHA-256、签名绑定或时间戳签发者检查。'
    }
    # 按受信任的签发时间验证两条链，避免把证书正常到期误判为历史签名无效。
    $at = $token.TokenInfo.Timestamp.LocalDateTime
    if ($at -gt (Get-Date).AddMinutes(5)) { throw '时间戳晚于当前时间，请核对系统时钟。' }
    $roots = Get-LumoraPublicRoots
    Assert-LumoraPublicChain $signer.Certificate '1.3.6.1.5.5.7.3.3' $at $roots $Cms.Certificates
    Assert-LumoraPublicChain $tsa '1.3.6.1.5.5.7.3.8' $at $roots $token.AsSignedCms().Certificates
    return $token.TokenInfo.Timestamp
}
