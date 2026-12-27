# 真机和真实账号验收清单

以下是仍未通过端到端验收的项目。模拟、启动成功或服务有响应都不能替代这些结果。记录版本、测试日期、通过/失败项以及去除个人数据的证据；不贴凭据、私聊、截图上的通知或私人任务内容。

| 待验项目 | 本次独立回归 | 仍需的环境或能力 |
|---|---|---|
| [#10](https://github.com/hns0307/EdgeNotificationHub/issues/10)、[#11](https://github.com/hns0307/EdgeNotificationHub/issues/11) | [#119](https://github.com/hns0307/EdgeNotificationHub/pull/119)、[#135](https://github.com/hns0307/EdgeNotificationHub/pull/135) | 专用 Todoist 项目及可在 Hub 关闭后执行、确认投递并持久去重的 Dot 接口。 |
| [#12](https://github.com/hns0307/EdgeNotificationHub/issues/12)、[#13](https://github.com/hns0307/EdgeNotificationHub/issues/13)、[#39](https://github.com/hns0307/EdgeNotificationHub/issues/39)、[#41](https://github.com/hns0307/EdgeNotificationHub/issues/41)、[#42](https://github.com/hns0307/EdgeNotificationHub/issues/42) | [#131](https://github.com/hns0307/EdgeNotificationHub/pull/131)、[#120](https://github.com/hns0307/EdgeNotificationHub/pull/120)、[#138](https://github.com/hns0307/EdgeNotificationHub/pull/138)、[#140](https://github.com/hns0307/EdgeNotificationHub/pull/140)、[#141](https://github.com/hns0307/EdgeNotificationHub/pull/141) | 隔离 Windows 11、受信的签名 MSIX、两个合成通知来源及测试收件箱。[#42](https://github.com/hns0307/EdgeNotificationHub/issues/42) 仍缺受支持的跨应用系统静音接口。 |
| [#14](https://github.com/hns0307/EdgeNotificationHub/issues/14) | [#136](https://github.com/hns0307/EdgeNotificationHub/pull/136) | 能读回 Dot 独立日周期、剩余量和重置时刻的正式来源。 |
| [#16](https://github.com/hns0307/EdgeNotificationHub/issues/16)、[#29](https://github.com/hns0307/EdgeNotificationHub/issues/29)、[#30](https://github.com/hns0307/EdgeNotificationHub/issues/30)、[#33](https://github.com/hns0307/EdgeNotificationHub/issues/33) | [#137](https://github.com/hns0307/EdgeNotificationHub/pull/137)、[#127](https://github.com/hns0307/EdgeNotificationHub/pull/127)、[#139](https://github.com/hns0307/EdgeNotificationHub/pull/139)、[#132](https://github.com/hns0307/EdgeNotificationHub/pull/132) | 真实混合 DPI 横竖双屏、实体键鼠、实际断开和重接。 |
| [#32](https://github.com/hns0307/EdgeNotificationHub/issues/32)、[#34](https://github.com/hns0307/EdgeNotificationHub/issues/34)、[#40](https://github.com/hns0307/EdgeNotificationHub/issues/40) | [#128](https://github.com/hns0307/EdgeNotificationHub/pull/128)、[#133](https://github.com/hns0307/EdgeNotificationHub/pull/133)、[#134](https://github.com/hns0307/EdgeNotificationHub/pull/134) | 干净的 Windows 11 x64 用户环境、未预装 .NET Desktop Runtime、真实注销和登录。 |

## #10 / #11：待办同步和 Dot 到期提醒

开始前确保 Todoist 邮箱已验证，并明确允许使用一个测试项目及合成任务。先从 Hub 与 Codex Skill 分别核对同一项目 ID 和同一 Todoist 任务 ID。应用内修改只在明确点击新增或完成时提交；不要用私人待办试验。

| 用例 | 预期 |
| --- | --- |
| 由 Codex 新增/改名，Hub 刷新 | 只看到同一条任务的更新，不重复，不显示其他项目 |
| 关联测试 Issue、完成或删除任务 | 原 Issue 链接正确；完成、删除或移出项目的任务不残留 |
| 对测试任务设置明确含时区的到期时刻，退出 Hub | Dot 可独立读取，仍在指定时间通知 |
| 在原到期前改期、完成或重试提醒检查 | 原时刻不再发，完成后不发；同一任务 ID 加同一到期时刻只发一次 |

不要给只有日期的截止项臆造时刻；用固定时区的定时用例来验收到点通知。验收同时区分 Hub 关闭和 Windows 关机，避免把同一台 Windows 上的本地提醒算作 Dot 云端能力。用完撤下测试提醒。

## #12 / #13：MSIX、Windows 通知和 GitHub

在隔离 Windows 11 x64、仅有测试数据的账号进行。签名必须与 MSIX 清单的发布者匹配，且在该环境已获信任；不建议在日常电脑信任未知发行者。未签名 MSIX 和便携版均不算完成这项测试。

1. 正常安装签名 MSIX 后从开始菜单启动。初始监听关闭；只有点击开启才弹系统授权。拒绝或关闭弹窗后不得读取。
2. 各从两个测试应用发送一条带唯一编号的 Toast，核对应用、未读、重复刷新；静音或持续关闭只影响 Hub，系统通知中心仍保留。撤权应清空 Hub 的真实消息。没有稳定来源字段时不要按群名猜测。
3. 用获准的 GitHub 测试收件箱，在应用内手动开启只读读取。核对一条 Issue 与一条 PR 的原始链接和分页，不标记已读、不自动创建待办。
4. 为同一个测试 Issue 触发一条 Windows 通知，确认两处只计一次。不同仓库的同名条目应保留两条。停止任意来源后，另一来源仍可正常显示。

## #14：Dot 日额度

Codex 5 小时和 7 天窗不是 Dot 日额度。没有可验证、明确标识 Dot 日额度的正式数据来源时，继续显示「暂不可用」，不要使用历史值推算。若将来可用，再实测刷新、过期、重置和受限状态。

## #16、#29、#30、#33 实体鼠标、键盘、双屏与拔插

使用最新经验证的便携预览，完整解压。可用临时档案隔离布局，不动平时的配置：

```powershell
.\App\EdgeNotificationHub.exe --profile "$env:TEMP\edge-hub-physical-check.db"
```

- 横屏和竖屏使用不同的 Windows 缩放。拖标题分别贴到四边，从没有可见细条的同一条边两端进入应能唤出，越过 Hub 的边界应不弹出。
- 从侧边、顶部的不同位置和可用角拖动缩放，贴屏边不跑位；鼠标快速移回时，不应卡住或闪跳。点一张卡、右键另一张、跨区拖第三张，依次确认打开、菜单、移动互不误触。
- 验证固定不等于置顶、透明度调节后可读且重启保留。测试一组可录制快捷键的按下和松开；按住主键并另按其他键不触发。若硬件不向 Windows 暴露 Fn，不把它记为 Hub 回归。
- 把 Hub 放到竖屏并收起，使用系统允许的安全方式断开该屏。确认在主屏仍能呼出；重新接入后检查原位置恢复。记录屏幕排列、缩放以及测试是否使用了实际拔插。

在两块屏幕上分别拖动单卡右边、底边和右下角，确认不打开详情、不改变面板尺寸。缩放过程中让另一测试应用出现或消失，松开后核对结果。切换横竖排并重启，再单独重置一个方向。收起时核对短线以外的区域不挡下层窗口点击。

### #33 快捷键松开触发

在 Windows 桌面会话中运行 `dotnet run --project checks/EdgeNotificationHub.Checks -c Release -r win-x64 -- --release-hotkey`。检查程序使用临时布局，短暂注册 Ctrl+Alt+Shift+F24 和用于制造冲突的 Ctrl+Alt+Shift+F23。它只向自己的窗口投递测试消息，按触发次数验收，不发送全局按键。若测试组合已被其他程序占用，保留原有绑定，换到可用的测试会话运行。

实体键盘仍需在隔离布局下验收。先确认 Ctrl+Alt+Space 可用，分别保存「按下」与「松开」模式。切换到其他应用后，按住组合键等到出现按键重复，先放开 Ctrl 和 Alt，再放开空格。松开模式应只在空格放开后呼出一次。另按其他键应取消本次呼出。重新录入同一组合时，松开不应呼出，退出录入后下一次可正常呼出。验证 Esc 取消、保存冲突、重启恢复，并检查没有覆盖原绑定。

## #39 / #41 / #42 单条移除与静音范围

按[签名 MSIX 复测步骤](windows-notification-test.md)操作。每轮只用带测试编号的消息，记录目标和对照的数量，不记录正文。

- 先验证默认不移除、显式只移除指定的一条，再用新消息开启读后移除。批量已读、过滤、静音和打开分组不应触发移除。操作时如果原通知已变或无法核对，应明确提示未同步。关闭联动后再读另一条，第一条的延迟结果不能出现在新详情上。
- 从系统划掉一条，刷新并重启核对活动列表和角标。重复自检时要核对应用标识和编号。撤权后清空真实快照，重新获权不应自动重放操作。
- 对来源 A 和 B 分别记录横幅、声音及通知中心留存。Hub 的临时静音、持续关闭和提前恢复都只影响本地显示。退出期间到期后，只恢复仍在系统中的消息。手动调整的 Windows 设置应保持。跨应用系统静音尚未接通。

## #32 / #34 / #40 安装、体积与登录启动

1. 从同一提交构建自包含 ZIP、Setup 及未签名 MSIX。按[打包对照](setup-compression.md)核对压缩前后下载和展开字节，记录安装器文件版本、源码提交和 SHA-256。不要将未签名包当作可信发行物。
2. 在未预装 .NET Desktop Runtime 的干净 Windows 11 x64 中，分别直接打开解压后的 `App\EdgeNotificationHub.exe` 和通过开始菜单启动安装版。检查贴边、快捷键、SQLite 布局、GitHub 入口、许可和默认不开机启动。不要绕过系统安全提示。
3. 普通版先在默认关闭时真实注销、登录，再启用登录启动并重复。确认仅有一个进程、无焦点抢占、贴边或快捷键可唤起。覆盖升级后检查布局、主题、快捷键和自启选择。Windows 禁用时应提示限制。关闭后再登录应不启动。
4. 在开启自启的情况下卸载，检查安装文件、快捷方式、卸载项和 Hub 自己的登录项均移除，个人配置仍在。MSIX 的启动项使用另一套接口，单独记录。

### 可重复的便携包入口检查

面向 main 的 Setup 作业在同一临时 Windows Server 上完成卸载和同提交体积核对后，运行 `checks/WindowsPortableLaunch.ps1`。它只接受上一步留下的合成升级配置。脚本在含中文和空格的目录解压当前 ZIP，直接运行 `App\EdgeNotificationHub.exe`，关闭后移动目录再启动。两次均检查真实窗口、随包 CoreCLR 和 SQLite 模块、分区、主题、快捷键及登录项。首次启动还需处理模拟的待写回隐私偏好，第二次确认已经持久化。日志应同时出现 `PASS #34 portable extracted` 和 `PASS #34 portable relocated`。

该检查不能替代未预装 .NET 的 Windows 11、真实登录或通知授权验收。无需在个人桌面运行此脚本。
