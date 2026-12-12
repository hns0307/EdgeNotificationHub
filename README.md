# Edge Notification Hub

Windows 11 x64 的独立 WPF 贴边面板。便携版和 MSIX 版均可查看本机系统状态和 Codex 剩余额度。通知在便携版使用演示数据，在 MSIX 版需手动开启并授权。待办和 GitHub 仍为演示。

## 启动

双击 `artifacts\win-x64\EdgeNotificationHub.exe`，或在项目根目录运行：

```powershell
.\artifacts\win-x64\EdgeNotificationHub.exe
```

便携目录自带 .NET 10 x64 运行时。移动便携版时请保留整个 `win-x64` 目录。默认布局数据库是 `%LOCALAPPDATA%\EdgeNotificationHub\layout.db`。测试时可用 `--profile <数据库路径>` 启动独立布局。

使用 .NET 10 SDK 从源码启动或重新发布：

```powershell
dotnet run --project .\src\EdgeNotificationHub
dotnet publish .\src\EdgeNotificationHub -c Release -r win-x64 --self-contained true -o .\artifacts\win-x64
```

## 额度

「资源与状态」里的额度卡沿用原卡位。卡面列出 Codex 各周期剩余比例和独立的 Dot 日额度。悬停或点「详情 ›」查看重置时间与最后成功读取时间，均按 Windows 本地时间显示。详情页可以手动刷新。按 Esc 或点「返回卡片」退出。

- 需要本机已有可用的 Codex CLI 和登录状态。Hub 优先查找本机 OpenAI Codex 安装目录，再从 PATH 查找 codex.exe。通过标准输入输出启动本地 App Server，完成握手后仅请求 `account/rateLimits/read`，随后关闭该子进程。Hub 不读取登录 token，不发起登录、不启动对话、不消耗重置次数。App Server 查询最新数据可能需要联网。
- 剩余比例为 100% 减去 `usedPercent`。周期与重置时间来自各自窗口，不默认固定为 5 小时或 7 天。优先读取 `rateLimitsByLimitId.codex`，兼容旧版单一 `rateLimits`。只接受明确标识为 Dot 的独立日周期，缺少时显示「暂不可用」。
- 卡片页或额度详情页展开时，首次读取后约每 5 分钟刷新，遇到更早的重置时间会提前重读。收起时不发起新请求。查询失败会隐藏旧数值、注明上次成功时间并约一分钟后重试。不在 SQLite 保存额度或原始响应。

接口说明见 [OpenAI Codex App Server](https://developers.openai.com/codex/app-server/)。

## 系统状态

在「资源与状态」分区找到「系统状态」，旧布局会保留原来的卡位。卡面显示本机 CPU、物理内存和 GPU 用量。点「进程 ›」可在原面板内查看只读任务管理器。拖动卡片其他区域仍可排序、跨区。

- 输入进程名或 PID 筛选。点击进程、CPU、内存或 GPU 列头排序，再点一次反向排序。「暂停」只冻结视图，点「继续」恢复采样。按 Esc 或点「返回卡片」退出详情。
- 展开时约每两秒采样，收起后暂停。首次采样及长时间收起后需等待下一次采样才能得到区间使用率。只有进入详情页才枚举进程。不读命令行、窗口标题或文件内容，不保存进程列表，不提供结束进程或修改优先级操作。
- CPU 为整机忙碌时间比例，进程按整机逻辑处理器总量归一化。总内存为物理内存减去可用量，进程内存为工作集（M 为 MiB，G 为 GiB），共享页可能在多个进程出现。GPU 取最忙引擎的使用率，分进程显示该进程占用最高的引擎。不同采样时段及统计口径可能与 Windows 任务管理器略有差异。
- 「…」表示等待采样，「—」表示没有可读样本，例如进程未提供 GPU 计数器、驱动不支持或权限受限。无需账号、管理员权限或额外监控软件。

采样接口参考 [GetSystemTimes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes)、[Process V2](https://learn.microsoft.com/en-us/windows/win32/perfctrs/handling-duplicate-instance-names) 与 [PDH 计数器数组](https://learn.microsoft.com/en-us/windows/win32/api/pdh/nf-pdh-pdhgetformattedcounterarrayw)。

## 通知试用

- **直接试用**。在便携 EXE 右上角点「通知演示」，初始有 QQ 两条、日历一条。可设为已读、静音 1 小时或持续关闭。在同一页点「恢复显示」可立即撤销规则。点「返回卡片」或按 Esc 返回。便携入口不会请求通知权限。
- **MSIX 构件**。`artifacts\EdgeNotificationHub-0.4.0-x64-unsigned.msix` 未签名，不能直接作为受信任安装包试用。待具备与清单发布者匹配的受信任签名、获准安装并有无私人数据的隔离 Windows 11 环境后，再按下方步骤验收。无需改动日常使用的电脑。

1. 从开始菜单启动已签名安装的 Edge Notification Hub。打开「通知」应显示「监听已关闭」。只有点击「开启只读监听」才请求 Windows 授权。拒绝或关闭提示后应停止读取，不自动重试。
2. 在隔离测试账户允许访问，由两个测试应用各发送带唯一测试编号的合成 Toast，等待约 5 秒。检查来源、消息、计数及连续刷新无重复。系统通知中心清除一条测试消息后，Hub 应同步减少。
3. 在 Hub 静音一个来源、持续关闭另一个来源，确认 Windows 通知中心仍保留测试消息。重启后监听应保持关闭，规则仍可恢复。重新开启后检查静音到期。在隔离环境撤权后，下一轮检查应移除消息并显示撤权提示。

**范围与隐私**。Windows 提供的应用标识 AUMID 用于分组，每个有可见消息的应用一张卡。缺少标识就跳过，缺少标准文本只显示占位。暂不从标题猜测 QQ 群名。每次读取当前 Toast 快照，按应用与通知 ID 去重。未读是 Hub 本次监听中尚未手动标为已读的消息数。静音和关闭只隐藏 Hub 卡片、正文和角标，到期恢复仍在系统列表里的消息。

SQLite 保存卡位的应用标识摘要、过滤规则对应的应用名与到期时间。消息原文和已读状态仅在内存中使用，停止、撤权或退出时清除。不写原文日志、不上传、不读取聊天记录、不对系统通知执行写入或清理操作。演示与真实来源的规则相互独立。

使用 PowerShell 7 在项目根目录重建便携版和未签名包，或单独检查现有包。打包使用 NuGet 还原的微软 MakeAppx，无安装或签名步骤。

```powershell
$env:NUGET_PACKAGES = Join-Path (Get-Location) '.nuget'
.\packaging\Publish.ps1
.\packaging\Verify.ps1
```

实现参考 [微软通知监听指南](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener) 和 [MSIX 桌面应用清单](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-manual-conversion)。

## 操作

- 拖动面板标题到目标显示器的上、下、左、右边缘后松开。窄竖栏默认 320 × 592 DIP，矮横栏默认 780 × 258 DIP。移出约 650 毫秒后收起，碰到细条即可展开。面板按目标屏幕的工作区定位。有任务栏占用工作区时，请在工作区与任务栏的交界处找细条。
- 默认按 `Ctrl+Alt+Space` 呼出面板。用「快捷键」更换组合。保存遇到占用时会提示，已生效的旧组合仍可用。
- 「固定」让贴边面板保持展开，「解除贴边」回到浮动位置，「退出」关闭程序。
- 展开后，拖动内侧边缘中间的短手柄来调整宽度或高度，拖动角部的小手柄可以同时调整两者。贴边的一侧保持对齐当前屏幕的工作区。窄竖栏、矮横栏和浮动窗口分别记住尺寸，重启后恢复。点击右下角「默认尺寸」可恢复当前外形的默认大小。
- 点击「＋ 分区」新增。直接编辑分区名，按 Enter 或离开输入框保存。删除分区时，卡片移到相邻分区。删除最后一个分区时，卡片移入「未分区」。
- 拖卡面可在同区排序，也可拖到别的分区，包括空白分区。横排和竖排各自记录手动顺序，共用分区归属。跨区时，另一种排列中的该卡放在目标分区末尾。「自动」在窄竖栏使用竖排，在矮横栏使用横排。
- 卡片显示紧凑摘要，悬停可以看详情。横排卡片可以用滚轮或滚动条浏览。矮横栏中的分区并排放置，分区较多时可用面板底部滚动条继续浏览。
- 拔掉面板所在的显示器时，Hub 用同一侧边缘回退到主屏。原显示器恢复且设备标识可识别时，可恢复原先的贴边位置。

## 后续接口

`CardContracts.cs` 定义共用的 `HubCard`、`ICardSource`、基于稳定 ID 和同步游标的 `ISharedTaskSource`，以及带版本号的 `ExtensionCards`。由 WPF 统一渲染卡片。

| 接入项 | 后续实现边界 |
| --- | --- |
| Todoist 与 Dot | Hub 和项目级 Codex Skill 共用 Todoist 项目与任务 ID，并关联稳定的仓库和 Issue ID。Hub 按游标增量同步，Skill 定义操作方式。Dot 待验包括关机后读取云端截止项、改期或完成抑制过时提醒、同一截止时间去重。 |
| Windows 通知 | 待验证签名安装与真实 Toast 链路。有可靠来源字段后再开放更细分类。 |
| 额度 | Codex App Server 已接入。Dot 独立日额度待有真实来源后验证。 |
| GitHub | 只读通知按仓库分组，打开原 Issue 或 PR，并与 Windows 通知去重。 |
| 系统 | 内置只读视图已接入。Argus 和 OpenTaskbar 仍为可选的后续入口。 |
| 扩展 | 使用独立子进程交换版本化 JSON，WPF 使用内置模板统一渲染。 |
| 主题 | 主题配色作为后续独立收尾项。 |

见 [验收结果](ACCEPTANCE.md) 和 [第三方许可](THIRD-PARTY-NOTICES.md)。
