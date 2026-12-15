# Windows 通知 · 本地签名与自检

2026-12-13，本机 Windows x64。Release 检查通过。未签名包的清单与权限已核对，421 个应用文件和便携版一致。另生成专用 SHA-256 签名测试副本，Windows Authenticode 和 SDK SignTool 验签通过。当前用户安装状态 Ok，签名类型 Developer。通过开始菜单应用标识启动后，自动化确认「Windows 通知」「监听已关闭」「开启只读监听」「发送测试通知」，没有出现「通知演示」。

## 用户验证

1. 在开始菜单打开 Edge Notification Hub，点「通知」。便携版仅有演示。保持只运行需要的实例，避免快捷键冲突。
2. 从 0.5.5 起，点「通知设置」，或展开「设置 → 通知与集成 → Windows 通知」，按需点「开启只读监听」。此权限允许访问所有应用留在通知中心的通知。拒绝时不重试。从 0.5.1 开始，启动 Hub 时只检查现有权限。旧版已授权则自动恢复，未授权时须手动开启。点「停止监听」后重启仍保持关闭，手动重新开启即可恢复。此功能不改变 Windows 开机启动设置。
3. 展开「测试与诊断」后点「发送测试通知」。Hub 向 Windows 提交一条无个人信息的本地 Toast，仅在后续快照读到相同随机编号时报告成功。约每 5 秒刷新，25 秒仍未匹配则提示超时。发送被禁用时请核对 Windows 是否允许此应用发送通知。Hub 不会清除这条系统通知。
4. 点「停止监听」清除 Hub 内的消息。如需撤权，在 Windows 设置中关闭该应用的通知访问。请只报告测试结果，无需提供私人消息或截图。

合成测试已验证无授权时不能发起自检、回读、超时、停止、撤权、去重、静音和重启恢复规则。用户已确认 0.5.0 的真实授权与测试 Toast 回读成功。跨应用分组、静音到期和撤权仍待实机验证。未用私人通知作为验收数据。

## 0.5.1 自动恢复验收

原位升级后从开始菜单入口启动，已有 Windows 授权下无需点击开启，即显示「停止监听」，测试通知按钮可用。正常关闭后第二次启动再次确认相同状态。未查看通知正文。未启用系统开机启动。本次按用户选择保留了旧版测试证书信任。

专项检查可使用 `dotnet run --project checks/EdgeNotificationHub.Checks -c Release -- --notifications`。手动停止后重启、重新启用、撤权、无授权及旧布局迁移均使用模拟监听器与真实 SQLite 验证。完整检查首次在桌面测试期间停滞，改用独立目录复跑通过。

## 构建和清理

使用 PowerShell 7，在项目根目录依次运行 `./packaging/Publish.ps1` 和 `./packaging/Sign-LocalTest.ps1`。脚本为每次测试生成 90 天、仅限代码签名的非 CA 证书，清理临时加密 PFX，保留已签名 MSIX 和公钥 CER。无时间戳，仅供本机临时试用。重新生成时证书指纹会变化，不能沿用上次的信任。正式发行需要独立的长期签名方案。

本次经授权仅将专用公钥证书加入本机 TrustedPeople，影响本机所有用户。没有加入受信任根。移除测试时从 Windows「已安装的应用」卸载 Edge Notification Hub，再用 certlm.msc 打开「受信任人」下的「证书」，按本次 CER 指纹精确核对并移除对应证书。不要仅按名称删除。

参考 [Microsoft 通知监听](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener) 和 [包签名证书](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing)。
