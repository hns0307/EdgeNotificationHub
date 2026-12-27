# Windows 通知 · 本地签名与自检

2026-12-13，本机 Windows x64。Release 检查通过。未签名包的清单与权限已核对，421 个应用文件和便携版一致。另生成专用 SHA-256 签名测试副本，Windows Authenticode 和 SDK SignTool 验签通过。当前用户安装状态 Ok，签名类型 Developer。通过开始菜单应用标识启动后，自动化确认「Windows 通知」「监听已关闭」「开启只读监听」「发送测试通知」，没有出现「通知演示」。

## 用户验证

1. 在开始菜单打开 Edge Notification Hub，点「通知」。便携版仅有演示。保持只运行需要的实例，避免快捷键冲突。
2. 从 0.5.5 起，点「通知设置」，或展开「设置 → 通知与集成 → Windows 通知」，按需点「开启只读监听」。此权限允许访问所有应用留在通知中心的通知。拒绝时不重试。从 0.5.1 开始，启动 Hub 时只检查现有权限。旧版已授权则自动恢复，未授权时须手动开启。点「停止监听」后重启仍保持关闭，手动重新开启即可恢复。此功能不改变 Windows 开机启动设置。
3. 展开「测试与诊断」后点「发送测试通知」。Hub 向 Windows 提交一条无个人信息的本地 Toast，仅在后续快照读到相同随机编号时报告成功。约每 5 秒刷新，25 秒仍未匹配则提示超时。发送被禁用时请核对 Windows 是否允许此应用发送通知。自检本身不会清除系统通知。
4. 点「停止监听」清除 Hub 内的消息。如需撤权，在 Windows 设置中关闭该应用的通知访问。请只报告测试结果，无需提供私人消息或截图。

合成测试已验证无授权时不能发起自检、回读、超时、停止、撤权、去重、静音和重启恢复规则。用户已确认 0.5.0 的真实授权与测试 Toast 回读成功。跨应用分组、静音到期和撤权仍待实机验证。未用私人通知作为验收数据。

## 单条移除与已读联动（#39、#41）

在已授权的通知版进入「设置 → 通知与集成 → Windows 通知」。两个选项独立，默认均关闭。普通 EXE、便携 ZIP 只提供演示。

- 「本次监听允许手动移除单条通知」在列表显示操作按钮，逐条确认，停止监听或重启后关闭。
- 「在 Hub 标为已读时，同时从 Windows 通知中心移除」首次开启需确认，之后按布局保存。仅主动打开一条未读消息或点击该条「标为已读」会触发移除。可以随时关闭，包括暂停监听时。不会对之前读过的消息补删，也不会自动重试。批量已读、查看已经批量标为已读的消息、打开来源、刷新、静音与过滤均不移除系统通知。

两条路径均在移除前核对 Windows 权限、来源应用标识、系统 ID、创建时间及原始文本分段。显示时折叠换行、拼接文本或截断预览，不会放宽移除核对。无法取得文本绑定时不移除。移除后检查快照，再通过 [GetNotification](https://learn.microsoft.com/en-us/uwp/api/windows.ui.notifications.management.usernotificationlistener.getnotification) 核实 ID 已不存在。若权限失效、内容变化或系统未确认，显示未同步或无法确认。本地单条已读仍退出活动列表。所有原文仅在内存中使用，停止监听或撤权即清除。单条已读只留进程内身份摘要，避免重新授权或刷新时反复出现；重启按系统现状重新读取。Windows 通知消失不会改变 QQ 等应用的收件箱或已读状态。

### 签名 MSIX 复测

在仅有合成数据的 Windows 11 x64 测试账号执行。旧版双 Toast 实测见 [0.5.4 验收记录](../ACCEPTANCE.md)，下列新流程仍须实机验证。

1. 关闭两个选项。连续发送同来源、不同编号的两条自检通知。打开第一条，确认正文可读，返回后列表和角标只剩第二条，Windows 保留两条。
2. 只开启手动移除，对第二条先取消，再确认移除。检查 Windows 仍有第一条。重启后核对手动开关复位，未移除的系统通知可重新读入。
3. 改用两条新编号，开启已读联动。确认不会补删旧消息。分别用新的一对消息验证查看、点击单条已读，两次均只移除目标项且不再弹窗。关闭联动后再读一条，Windows 应保留。随后从 Windows 划掉另一条未读通知，下一轮核对列表和角标。
4. 在详情页停止监听，或从详情进入设置后撤权。重新授权后返回列表，确认不会重新展示旧详情或同一标识下已变化的正文。
5. 再次开启联动，复测批量已读、静音、停止监听、重启与撤权。核对旧通知没有被补删。只记录测试编号、系统构建、授权状态和计数。

## 静音范围（#12、#42）

Windows 11 的 [UserNotificationListener](https://learn.microsoft.com/en-us/uwp/api/windows.ui.notifications.management.usernotificationlistener) 提供授权、读取、变更通知与移除操作，没有修改其他应用发送设置的接口。[ToastNotifier.Setting](https://learn.microsoft.com/en-us/uwp/api/windows.ui.notifications.toastnotifier.setting) 和 [AppNotificationManager.Setting](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.windows.appnotifications.appnotificationmanager.setting) 均为只读。[SuppressPopup](https://learn.microsoft.com/en-us/uwp/api/windows.ui.notifications.toastnotification.suppresspopup) 供发送者在提交自己的 Toast 前指定。收到通知后移除无法阻止已经发出的声音或横幅。

在「设置 → 通知与集成」可选择 Hub 内快捷静音 15 分钟、30 分钟、1 小时（默认）或 4 小时。也可以持续关闭，随时提前恢复。更改时长只影响新规则。临时规则按绝对到期时间保存，退出期间到期的规则在重新启动时失效。恢复时只显示仍在系统快照里的消息。

没有可靠的群组标识时不会扩大静音范围。Hub 不修改 Windows 的通知开关，不开启全局免打扰，也不会在恢复时回写用户设置。通知版有本地静音规则时，列表提供「打开 Windows 通知设置」。点击只打开 [ms-settings:notifications](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)，不传应用标识或消息。也可手动前往「设置 → 系统 → 通知」。

若想保留通知中心里的消息而减少打扰，在 [Windows 通知设置](https://support.microsoft.com/en-us/windows/experience/notifications-and-do-not-disturb-in-windows) 中选择目标应用，分别调整显示横幅、播放声音和在通知中心显示通知。这里的修改不会随 Hub 静音到期恢复。只静音特定群组请使用来源应用的设置。

2026-12-23 在 Windows 11 x64（10.0.26300）运行 `dotnet run --project checks/EdgeNotificationHub.Checks -c Release -r win-x64 -- --mute`。使用真实 WPF 列表、临时 SQLite、两个同名合成来源、可控时钟和模拟设置入口。即使两种移除选项都已开启，静音期间更新、提前恢复、到期、持续关闭及批量已读都不移除系统通知。还核对了主动点击的设置地址和启动失败时的手动路径。未打开真实设置或请求系统通知权限。

待在隔离的 Windows 11 环境用应用 A、B 分别验证。先记录两者提示音、横幅、通知中心留存的基线；只在 Hub 静音 A，核对 B 不受影响、A 仅从 Hub 消失，Windows 三项表现仍各自遵循系统设置。重复提前恢复、持续关闭及退出期间到期。手动更改 Windows 设置后再恢复 Hub 来源，确认系统设置保持用户最新选择。当前没有跨应用系统静音的实测通过记录。

## 0.5.1 自动恢复验收

原位升级后从开始菜单入口启动，已有 Windows 授权下无需点击开启，即显示「停止监听」，测试通知按钮可用。正常关闭后第二次启动再次确认相同状态。未查看通知正文。未启用系统开机启动。本次按用户选择保留了旧版测试证书信任。

专项检查可使用 `dotnet run --project checks/EdgeNotificationHub.Checks -c Release -- --notifications`。手动停止后重启、重新启用、撤权、无授权及旧布局迁移均使用模拟监听器与真实 SQLite 验证。完整检查首次在桌面测试期间停滞，改用独立目录复跑通过。

## 构建和清理

使用 PowerShell 7，在项目根目录依次运行 `./packaging/Publish.ps1` 和 `./packaging/Sign-LocalTest.ps1`。脚本为每次测试生成 90 天、仅限代码签名的非 CA 证书，清理临时加密 PFX，保留已签名 MSIX 和公钥 CER。无时间戳，仅供本机临时试用。重新生成时证书指纹会变化，不能沿用上次的信任。正式发行需要独立的长期签名方案。

本次经授权仅将专用公钥证书加入本机 TrustedPeople，影响本机所有用户。没有加入受信任根。移除测试时从 Windows「已安装的应用」卸载 Edge Notification Hub，再用 certlm.msc 打开「受信任人」下的「证书」，按本次 CER 指纹精确核对并移除对应证书。不要仅按名称删除。

参考 [Microsoft 通知监听](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener) 和 [包签名证书](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing)。
