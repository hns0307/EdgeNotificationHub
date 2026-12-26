# #34 · Windows x64 安装包压缩对照

## 2026-12-26 综合候选

[#78 的 Windows Setup 任务](https://github.com/hns0307/EdgeNotificationHub/actions/runs/51938277524)在同一次运行内对照两种打包配置。PR 头为 `26b191d`，两份 Setup 元数据都记录了 Actions 检出的测试合并提交 `dcd8a34f2c1b8deddbf8a8f63aca373ff827e208`。三种格式的应用 DLL 哈希一致。以下单位为字节。

| 格式 | 基线下载 | 当前下载 | 下载减少 | 基线展开 | 当前展开 |
|---|---:|---:|---:|---:|---:|
| 便携 ZIP | 73,564,826 | 70,970,112 | 2,594,714（3.53%） | 175,110,868 | 175,110,812 |
| Setup | 72,702,554 | 50,817,025 | 21,885,529（30.10%） | 175,211,336 | 175,062,068 |
| 未签名 MSIX | 72,479,850 | 72,384,600 | 95,250（0.13%） | 175,474,705 | 175,325,015 |

基线来自同一份源码的 `-Baseline` 打包选项。Setup 从非整体 ZIP 改用 LZMA2 ultra 整体压缩，同时分离调试符号。30.10% 包含两项变化，不能单独归因于 ultra 等级。Setup 展开量只计应用负载，未包括卸载器、用户数据或文件系统分配。ZIP 使用更强的压缩并去掉重复示例，当前 ZIP 中其他 .NET / WPF 文件压缩后仍占 52,909,111 字节。未发现捆绑的 GitHub CLI。保留自包含运行时。

该任务还在临时 Windows VM 中验证了开始菜单启动、升级和卸载。未验证无预装 .NET 的全新 Windows 11 或已签名 MSIX。要将比较表追加到本地报告，在完成两种配置的打包后运行 `./packaging/Measure-Release.ps1 -SummaryPath ./sizes.md`。只有完整校验通过才会追加表格。

## 2026-12-23 安装包压缩等级实验

2026-12-23 在 Windows 上以 [#47](https://github.com/hns0307/EdgeNotificationHub/pull/47) 的 `cf80cef` 文件树构建 0.5.5 自包含候选。测试使用本地等内容快照 `85df126`、.NET SDK 10.0.302 和 Inno Setup 7.1.1 x64。下表以字节计。所有本地测试包均未发布。

## 同一份应用文件

同目录、同文件顺序、同一套 420 个文件，合计 174,668,856 字节。仅改变 `Hub.iss` 的 LZMA2 等级，保持整体压缩。计时为单次编译，供参考。

| 等级 | Setup 下载字节 | 比 max 减少 | 编译用时 | 解压字典 |
|---|---:|---:|---:|---:|
| max | 51,329,579 | 0 | 28.4 秒 | 8 MB |
| **ultra** | **50,647,095** | **682,484（1.33%）** | 36.6 秒 | 32 MB |
| ultra64 | 50,412,538 | 917,041（1.79%） | 43.8 秒 | 64 MB |

选用 `ultra`。继续升到 `ultra64` 只再减少 234,557 字节，安装时的解压字典翻倍。字典大小取自 [Inno Setup 文档](https://jrsoftware.org/inno-setup/documentation/topic_setup_compression.htm)，这里只估算压缩相关的内存需求。应用启动后的内存没有测量。Setup 的应用负载保持不变，未计入卸载器、文件系统分配和用户数据。

## 发行附件对照

[0.5.0](https://github.com/hns0307/EdgeNotificationHub/releases/tag/windows-assets-v0.5.0) 和 [0.5.3](https://github.com/hns0307/EdgeNotificationHub/releases/tag/windows-assets-v0.5.3) 的本机归档已逐个核对公开 SHA-256。历史版本有功能差异，优化收益只取上方同负载对照。

| 构建 | Setup 下载 | 便携 ZIP 下载 / 展开 | 未签名 MSIX 下载 / 展开 |
|---|---:|---:|---:|
| 0.5.0 预发行 | — | 88,696,439 / 216,892,414 | 87,663,119 / 217,255,228 |
| 0.5.3 预发行 | 51,296,505 | 70,715,573 / 174,607,440 | 72,138,397 / 174,836,331 |
| 0.5.5 本地归档 `35bdaec` | 51,315,657 | 70,741,035 / 174,667,995 | 72,160,154 / 174,888,993 |
| #47 候选 + ultra | 50,647,095 | 70,757,348 / 174,715,619 | 72,175,867 / 174,931,291 |

0.5.0 ZIP 的 `gh.exe` 单项占 15,440,030 压缩字节，展开 42,402,104 字节。[0.5.3 已改用直接连接](github-0.5.3.md)，本次未重复计入。这次压缩调整仅用于 Setup。ZIP 仍使用 SmallestSize，MSIX 的通知能力声明保持不变。

候选 ZIP 有 424 项。根据 `EdgeNotificationHub.deps.json` 的 runtime、native 和资源分类汇总，原生 DLL 和语言资源单列。容器头等另占 62,676 字节。

| 组别 | 文件数 | 展开字节 | 压缩字节 |
|---|---:|---:|---:|
| .NET 托管库 | 171 | 63,164,024 | 27,547,711 |
| Windows Desktop / WPF 托管库 | 48 | 48,858,072 | 20,079,402 |
| 原生依赖，含 SQLite | 21 | 27,175,968 | 12,692,312 |
| Windows SDK / WinRT | 2 | 25,406,544 | 6,319,274 |
| 语言资源 | 156 | 8,681,320 | 3,409,543 |
| Hub、配套库、启动脚本和模板 | 12 | 1,275,103 | 600,365 |
| 文档和许可 | 14 | 154,588 | 46,065 |
| GitHub CLI 可执行文件和调试符号 | 0 | 0 | 0 |

## 复现

在干净检出中使用 PowerShell 7，先将 `$compiler` 设为已验证的 ISCC.exe 全路径。每次都用新目录。脚本中的 `-Baseline` 是旧的逐文件 ZIP 方案，不能用作本次 max 对照。

```powershell
$ErrorActionPreference = 'Stop'
$root = Join-Path $PWD 'artifacts/compare'
./packaging/Publish.ps1 -OutputRoot $root
./packaging/New-SimplePortableZip.ps1 -OutputRoot $root
$payload = (Get-Item -LiteralPath "$root/win-x64").FullName
./packaging/Assert-PublishPayload.ps1 -Directory $payload
$src = Get-Content ./packaging/Hub.iss -Raw -Encoding utf8
if ($src -notmatch '(?m)^Compression=lzma2/ultra\r?$') { throw 'Check Hub.iss compression first' }
foreach ($level in 'max','ultra','ultra64') {
    $dest = (New-Item -ItemType Directory -Path "./artifacts/$level").FullName
    $script = Join-Path $dest 'Hub.iss'
    $src.Replace('Compression=lzma2/ultra', "Compression=lzma2/$level") |
        Set-Content -LiteralPath $script -NoNewline -Encoding utf8BOM
    & $compiler /Q '/DVersion=0.5.5' "/DPayload=$payload" "/DDestination=$dest" $script
    if ($LASTEXITCODE) { throw "ISCC failed for $level" }
    Get-Item "$dest/*-Setup-x64.exe" | Select-Object FullName,Length
}
./packaging/New-Setup.ps1 -Compiler $compiler
```

本轮用 `New-Setup.ps1` 复核了正式入口。生成的 EXE 与上表 `ultra` 样本 SHA-256 一致，均为 `ACED175EE46FB9AF29DBBD0AA0E842456DEA1F47956A8C6D964BA5F9DD672045`。构建前只修改了 `Hub.iss` 的压缩等级，元数据如实记录 `Dirty=true`。Setup 暂存目录和便携目录中 420 个文件的相对路径及 SHA-256 一致，MSIX 通过 `Verify.ps1` 的双向校验。不同提交的程序集版本信息可能影响结果。

本次只编译安装程序。安装、升级、卸载、无预装 .NET 的全新系统及真实通知仍需按[安装验收步骤](release-0.5.2.md)与[通知验收步骤](windows-notification-test.md)独立验证。
