# 0.5.2 Windows x64 本地候选包

2026-12-13，源码提交 `5a3fb363586bf6aaa497d5abb8c2202d690e2356`，.NET 10 自包含，Inno Setup 7.1.1 x64。安装包与 MSIX 均未签名。此候选没有替换公开附件、已安装的 0.5.1 MSIX 或其权限。普通安装版和 ZIP 的 Windows 通知仅供演示。

## 同一提交对照

以下按十进制 MB 计算。Setup 的展开值为应用负载，不含卸载器。ZIP 和 MSIX 的展开值为全部条目原始长度之和，不是文件系统实际分配的磁盘块。

| 格式 | 对照下载 MB | 优化下载 MB | 减少 | 对照展开 MB | 优化展开 MB |
|---|---:|---:|---:|---:|---:|
| Setup EXE | 86.884 | 61.991 | 28.65% | 217.084 | 216.970 |
| ZIP | 88.745 | 85.750 | 3.37% | 217.002 | 217.002 |
| 未签名 MSIX | 87.727 | 87.655 | 0.08% | 217.393 | 217.279 |

Setup 从逐文件 ZIP 改成 LZMA2 整体压缩，安装后程序目录总文件长度实测 221,544,227 字节，含卸载器。ZIP 原已排除调试符号，使用 SmallestSize 并移除重复配置模板。MSIX 与 Setup 将 113,940 字节 PDB 单独保存在构建目录。没有强制裁剪 WPF，未删除运行时或原生依赖。两组构建中 421 个必需文件逐项 SHA-256 相同。

| 优化 ZIP 分组 | 展开 MB | 压缩 MB |
|---|---:|---:|
| .NET、WPF 及其余运行文件 | 124.566 | 52.787 |
| GitHub CLI | 42.402 | 15.037 |
| 应用与 SDK | 26.580 | 6.881 |
| 原生依赖（含运行时组件） | 23.313 | 10.942 |
| 文档与许可 | 0.140 | 0.040 |

分组按文件名，压缩值不含容器头。若改用本机已有 gh，按 ZIP 条目扣减的估算下载量为 70.713 MB，但未安装 gh 的用户无法立即使用 GitHub。按需下载也需要单独确认及完整性校验。本版保留固定哈希的 gh，未自动下载或另发缺功能的轻量版。

## 验收与限制

- 通过当前用户临时安装，检查桌面图标默认不创建、开始菜单与卸载项。由开始菜单快捷方式带独立布局启动，GitHub 入口可见，通知为演示。首次安装和同版本覆盖复装退出码均为 0。复装前后测试布局文件哈希一致，重开显示 F14 和松开触发。安装的 421 个应用文件与独立发布目录完全匹配。
- 离屏测试无法激活窗口，随后在安装版实际窗口用 UI Automation 点击录入并定向发送合成按键消息。Esc 和焦点离开均恢复原组合，F14 写入测试 SQLite。默认恢复、取消、Win32 占用保持旧绑定及按下/松开状态机有程序检查。实体 Ctrl+Alt+Space、Fn 和录入时真实旧键抑制未实测。
- 使用注册卸载器后，普通版目录、快捷方式与卸载项均消失，独立测试布局保留。原签名 MSIX 状态仍为 Ok。ZIP 解压后 421 个文件逐一校验通过，从启动脚本打开，GitHub 入口可见，正常退出。无配置、数据库、令牌或密钥作为发布输入，第三方许可随包。
- 已有开发环境上的自动化安装、同版本复装与卸载，未验证全新无 .NET 的系统、交互安装向导、跨版本升级或实体双屏操作。四边、工作区和布局回归由原检查程序覆盖。没有在普通安装版上读取私人通知或收件箱。

## 复跑

准备 PowerShell 7、.NET 10 SDK 与已核验的官方 Inno Setup 7.1.1。在干净检出中设置 $compiler 为 ISCC.exe 绝对路径，运行以下命令。程序不会覆盖现有同名 EXE 或 ZIP。

```powershell
foreach($base in $false,$true){
 $output=Join-Path (Get-Location) 'artifacts/release'
 if($base){$output=Join-Path $output 'baseline'}
 ./packaging/New-Setup.ps1 -Compiler $compiler -Baseline:$base
 ./packaging/Publish.ps1 -OutputRoot $output -Baseline:$base | Out-String -Stream | Where-Object {$_ -match 'PASS|错误|error |Hash :|成功|failed'}
 ./packaging/New-SimplePortableZip.ps1 -OutputRoot $output -Baseline:$base|Format-List Hash
}
./packaging/Measure-Release.ps1
```

## SHA-256

- Setup EXE `A78CFE3E2B2520CF106FE6F8D203F5A996792C27D3D97AECEDB20CEFF75A5B6F`
- ZIP `CB5788C13D235B7CF4955D8A996258A996B8620666D5DF07A6C9B6B25D74BFCC`
- 未签名 MSIX `2DD603E63956A5FBFD2A7FA6D8ACDF523912622B2FD18A5CACC45ECB2ECAE45F`

## 后续构建的核验方法

当前打包脚本在生成 Setup、MSIX 和便携 ZIP 前，按发布目录的 `EdgeNotificationHub.deps.json` 核对 win-x64 运行文件，按仓库第三方声明核对许可。缺失核心文件、额外的测试程序集、`github.dpapi` 或混入许可目录的本地文件会中止打包。生成 MSIX 时请为每次构建选择新的输出目录。保留同名产物时，换用新的检出目录执行上面的对照流程。

Setup 旁的 `.exe.json` 包含版本、源码提交、工作区是否有改动、安装程序和主程序集的 SHA-256、下载及应用负载字节数。使用干净检出生成两组包，确认 `Dirty` 为 `false`。运行 `Measure-Release.ps1` 会核对两组提交、安装程序哈希和三种格式中的主程序集哈希。可在 PowerShell 7 下单独运行 `./checks/PortableZipChecks.ps1`，使用合成附件验证拒绝条件。

干净 Windows 11 x64 的跨版本验收仍需另做。请使用没有预装 .NET Desktop Runtime 的测试用户环境，分别记录下列结果。

1. 安装旧版，从开始菜单启动，验证贴边、SQLite 布局、主题、快捷键和 GitHub 公开示例。默认不启用登录启动，退出 Hub 后注销并重新登录，确认没有 Hub 实例。
2. 在 Hub 设置启用登录启动，退出后覆盖升级。重新登录后确认只运行一个收起的实例，前台窗口未被 Hub 激活。用快捷键呼出并核对布局、主题和快捷键。检查 Windows 禁用该启动项后 Hub 会明确提示。
3. 在 Windows 恢复该项，再在 Hub 关闭它，重新登录验证不再启动。再次开启后卸载，核对当前用户的专用 Run 值、程序目录和快捷方式已清除，布局保留。签名 MSIX 的 StartupTask 需单独复测。
