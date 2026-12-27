param([string]$Root=(Join-Path $PSScriptRoot '../artifacts/release'), [string]$SummaryPath)
$ErrorActionPreference='Stop'
function Get-PayloadGroup([string]$name) {
    $leaf=[IO.Path]::GetFileName($name)
    switch -Regex ($name) {
        '(^|/)tools/gh\.exe$' { return 'GitHub CLI' }
        '\.pdb$' { return 'Symbols' }
        '(^|/)(licenses/|THIRD-PARTY|README|ACCEPTANCE)|^文档与许可/|^使用说明' { return 'Docs' }
    }
    if($leaf -match '^(EdgeNotificationHub|CommunityToolkit|Gong|Microsoft\.Data|SQLitePCLRaw|WinRT|Microsoft\.Windows\.SDK|todoist\.)' -or $leaf -like '*.cmd'){return 'App + SDK'}
    if($leaf -match '^(e_sqlite3|clr(gc|jit)|coreclr|host(fxr|policy)|mscord|msquic|vcruntime|D3DCompiler|DirectWriteForwarder|wpfgfx|PenImc|createdump|clretwrc|mscorrc)'){return 'Native'}
    return 'Other .NET / WPF'
}
$results=@{}
$commit=$null
$appHash=$null
foreach($variant in 'baseline','.') {
    $results[$variant]=@{}
    $folder=Join-Path $Root $variant
    $zipFile=Get-Item "$folder/EdgeNotificationHub-*-win-x64-simple.zip"
    $setup=Get-Item "$folder/EdgeNotificationHub-*-Setup-x64.exe"
    $package=Get-Item "$folder/EdgeNotificationHub-*-x64-unsigned.msix"
    if($zipFile.Count -ne 1 -or $setup.Count -ne 1 -or $package.Count -ne 1){throw "Expected one ZIP, Setup and MSIX in $folder"}
    $meta=Get-Content -LiteralPath "$($setup.FullName).json" -Raw|ConvertFrom-Json
    if($meta.SHA256 -ne (Get-FileHash $setup.FullName).Hash){throw 'Setup checksum mismatch'}
    if(!$meta.Commit -or ($commit -and $meta.Commit -ne $commit)){throw 'Cannot compare different or unknown source commits'}
    if($meta.AppSHA256 -isnot [string] -or $meta.AppSHA256 -notmatch '\A[0-9a-fA-F]{64}\z'){
        throw "Cannot compare different or unknown Hub binaries: missing or invalid Setup AppSHA256 in $folder"
    }
    if($SummaryPath -and ($meta.Dirty -isnot [bool] -or $meta.Dirty)){
        throw 'Cannot compare different or unknown source trees in a same-commit summary'
    }
    if($meta.Dirty){Write-Warning "$variant was built with local changes"}
    $commit=$meta.Commit
    foreach($archive in $zipFile,$package){
        $zip=[IO.Compression.ZipFile]::OpenRead($archive.FullName)
        try {
            $entries=$zip.Entries
            if($entries.Where({$_.FullName -match '(?i)(^|/)(todoist\.project\.json|auth\.json|hosts\.yml|\.env)$|\.(dpapi|pfx|db|sqlite3?|log|pem|key|cer)(-|$)'}).Count){throw 'Private data detected'}
            $dll=if($archive.Extension -eq '.zip'){'App/EdgeNotificationHub.dll'}else{'EdgeNotificationHub.dll'}
            $stream=$zip.GetEntry($dll).Open()
            try { $hash=(Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
            if(($appHash -and $hash -ne $appHash) -or $hash -ne $meta.AppSHA256){
                throw 'Cannot compare different Hub binaries'
            }
            $appHash=$hash
            $totals=$entries | Group-Object {Get-PayloadGroup $_.FullName} | ForEach-Object {
                [pscustomobject]@{Group=$_.Name;Files=$_.Count;Bytes=($_.Group|Measure-Object Length -Sum).Sum;Compressed=($_.Group|Measure-Object CompressedLength -Sum).Sum}
            }
            $expanded=[long]($entries | Measure-Object Length -Sum).Sum
            $format=if($archive.Extension -eq '.zip'){'ZIP'}else{'MSIX'}
            $results[$variant][$format]=@{Download=$archive.Length; Payload=$expanded}
            "$variant $($archive.Extension) bytes=$($archive.Length) expanded=$expanded hash=$((Get-FileHash $archive.FullName).Hash)"
            $totals|Sort-Object Bytes -Descending|Format-Table -AutoSize
        }finally{$zip.Dispose()}
    }
    if($SummaryPath -and (($meta.PayloadBytes -isnot [int] -and $meta.PayloadBytes -isnot [long] -and $meta.PayloadBytes -isnot [double]) -or
        $meta.PayloadBytes -le 0 -or [long]$meta.PayloadBytes -ne $meta.PayloadBytes)){
        throw 'Expected a positive Setup payload byte count'
    }
    $results[$variant]['Setup']=@{Download=$setup.Length; Payload=$meta.PayloadBytes}
    "$variant Setup bytes=$($setup.Length) payload=$($meta.PayloadBytes) hash=$($meta.SHA256) commit=$($meta.Commit)"
}

# Append once, after both variants pass every identity and payload check.
if($SummaryPath){
    $lines=@(
        '### Windows x64 自包含包体积对照（字节）'
        ''
        '| 格式 | 基线下载 | 当前下载 | 下载减少 | 基线展开 | 当前展开 |'
        '|---|---:|---:|---:|---:|---:|'
        foreach($format in 'ZIP','Setup','MSIX'){
            $before=$results['baseline'][$format]
            $after=$results['.'][$format]
            '| {0} | {1} | {2} | {3} | {4} | {5} |' -f $format, $before.Download, $after.Download,
                ($before.Download - $after.Download), [long]$before.Payload, [long]$after.Payload
        }
        ''
        '基线与当前包使用同一源码提交。负值表示下载增大。Setup 展开量为应用文件总长，不含卸载器、用户数据和文件系统开销。MSIX 未签名。'
    )
    Add-Content -LiteralPath $SummaryPath -Value $lines -Encoding utf8
}
