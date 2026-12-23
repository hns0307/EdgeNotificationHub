# Edge Notification Hub

Windows 11 x64 的独立 WPF 贴边面板。便携版和 MSIX 版均可查看本机系统状态、Codex 剩余额度和 GitHub 通知。Windows 通知在便携版使用演示数据。MSIX 版首次需手动授权，之后启动 Hub 自动恢复。点「停止监听」后重启保持关闭。项目待办可按下文配置 Todoist。

<p>
  <img src="docs/images/hub-light.png" width="49%" alt="浅色浮动面板，顶部为四张工作卡，底部并排显示 Codex 额度和系统状态" />
  <img src="docs/images/hub-dark.png" width="49%" alt="深色浮动面板，通知显示未读角标，系统用量和额度以横条显示" />
</p>

浅色和深色预览使用示例数据。截图在 Wine 中渲染，字体与 Windows 11 实机可能略有差异。

## 安装版与便携版

普通 x64 安装包 `EdgeNotificationHub-0.5.5-Setup-x64.exe` 自带 .NET 10，安装到当前用户目录，开始菜单入口为 Edge Notification Hub (Desktop)。桌面快捷方式可选，默认不自启。此测试版未签名，不要绕过系统安全警告。升级或卸载前请退出普通版。卸载移除程序、快捷方式和该安装创建的登录启动项，默认保留用户布局。真实 Windows 通知请继续使用签名 MSIX。

在装有 Inno Setup 7.1.1 和 .NET 10 SDK 的 Windows x64 上使用 PowerShell 7 构建。运行 `./packaging/New-Setup.ps1 -Compiler 'ISCC.exe 的绝对路径'`。产物和 SHA-256 记录位于 `artifacts/release`。脚本使用独立发布目录，默认不覆盖同名安装包。附加 `-Baseline` 生成同功能的普通压缩对照包。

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

布局版本不兼容或数据损坏时，可以退出并用 `--profile` 选择其他数据库，也可以打开临时默认布局。临时布局不自动恢复通知监听，退出后不保留本次修改，原数据库会保留。

## 版本与更新

进入「设置 → 版本与更新」查看当前版本、安装类型和检查结果。默认在启动后通过 GitHub 公开 API 检查本仓库的正式版，成功后 24 小时内不再自动查询。可选「包括预发布版」，也可关闭自动检查后按需点击「检查更新」。临时恢复布局默认关闭自动检查。请求无需登录，不使用收件箱令牌。离线时约一小时后再查，手动检查也遵守 GitHub 限流和至少 30 秒的间隔。

发现新版时，首页显示一行提示。点击「查看」可查看版本、附件名及发布说明，点击「稍后」将在一天后重新检查。已看到的同一版本默认不重复提醒。布局记录检查时间、提醒选择和版本标识，不保存网址。

只有点击「下载」才会在默认浏览器打开本仓库对应的 x64 附件。普通安装版匹配 Setup EXE，便携版匹配简洁 ZIP，通知版仅匹配文件名标注为已签名的 MSIX。缺包、类型不明或只有未签名 MSIX 时只提供发布说明。文件名无法证明签名有效，安装前请核实发布者和签名。Hub 不会自动安装、更改证书信任或调整系统权限。

## 登录启动与单条通知

在「设置 → 窗口与贴边」切换「登录 Windows 时启动 Hub」。普通安装版只操作当前用户的专用 Run 值，覆盖安装保留，卸载核对完整命令后删除。MSIX 使用独立的 Windows StartupTask。两种安装分别设置，建议只开一个。系统禁用时请到任务管理器的启动应用中检查。便携版不注册。
登录启动带 --startup，有贴边就显示细条，未贴边则隐藏。用已设置的快捷键呼出，快捷键冲突时可从开始菜单再次打开同一实例。登录启动不会主动打开设置。

点击一条未读消息或其「标为已读」后，该条退出 Hub 活动列表并更新角标。默认保留 Windows 通知。已授权的签名通知版在「设置 → 通知与集成 → Windows 通知」提供两个独立选项，默认均关闭。

- 「本次监听允许手动移除单条通知」显示单条移除按钮，每条单独确认。停止监听或重启后关闭。
- 「在 Hub 标为已读时，同时从 Windows 通知中心移除」首次开启需确认，之后按布局保存。仅对主动查看或标记的一条未读消息生效。可随时关闭，包含暂停监听期间。移除失败会提示，Hub 保留本次已读结果，不在后台重试。

Windows 不提供逐条已读状态。两个选项都不会修改来源应用的收件箱。进入分组、全部已读、静音和过滤都不移除系统通知。在 Windows 划掉通知后，Hub 会在下次轮询更新。调整系统横幅和声音请使用「打开 Windows 通知设置」。

## GitHub 通知

在「我的工作」分区找到 GitHub 卡，点「查看」或右箭头。卡片较多时可以横向滚动。也可以从右上角「通知演示」或「通知」进入 GitHub。点「公开示例」可直接试用两个仓库的分组和网页跳转，不读取个人数据。点「停止」退出示例。

在「设置 → 通知与集成 → GitHub」点「打开令牌页面」，在 github.com 新建有期限的经典个人访问令牌，只选 notifications。GitHub 此接口不支持细粒度令牌。把令牌填入 Hub 密码框，点「连接并读取」。应用仅使用 GET，拒绝重定向。默认布局首次读取成功后使用 Windows DPAPI（当前用户）加密保存至布局目录 github.dpapi，正常退出后下次启动自动连接。同一 Windows 用户下的其他程序也可能解密，请勿共用账户。临时布局和 --profile 不保存也不自动读取。点「停止并清除授权」删除本机副本，令牌过期后需重新输入。请勿把凭据发给其他人或写进仓库。可在 GitHub 的 Tokens (classic) 中撤销。

已有官方 GitHub CLI 的用户也可选择「使用本机 CLI」，支持 Program Files 或当前用户 Programs 下的 GitHub CLI 目录。授权由本机 gh 管理，Hub 不读取其凭据文件。若需要可自行在终端运行

```powershell
gh auth login --hostname github.com --web --scopes notifications
```

- 仅 GET 未读通知。按仓库分组，按最近更新排序。最多读取前 10 页（每页 50 条），仅显示能确认原始链接的 Issue 和 PR。展开时按 GitHub 的刷新间隔检查，最短 60 秒。「停止」清除内存里的收件箱，不退出 GitHub 账号。
- 点标题在默认浏览器打开 github.com 原页面。Hub 不调用标记已读、评论、订阅、创建待办或其他写入接口。登录后的网页自身可能更新 GitHub 已读状态。Hub 不保存 GitHub 通知内容。
- GitHub 的计数单位是讨论线程。同一仓库、同一编号只计一次。Windows 只读监听同时开启时，能从 GitHub 来源、邮件标题或浏览器通知中明确识别的重复项归到 GitHub 卡。不会只按标题或单个编号合并。浏览器消息需要有明确的 github.com 站点标签或仅含原始链接。聊天正文嵌入链接、信息不足、引用多个目标时保留原通知。停止或读取失败后，仍在 Windows 通知中心的消息恢复显示，沿用本地静音规则。

接口与权限参考 [GitHub 通知 API](https://docs.github.com/en/rest/activity/notifications#list-notifications-for-the-authenticated-user) 和 [GitHub CLI 登录](https://cli.github.com/manual/gh_auth_login)。新版不再捆绑或自动下载 GitHub CLI。旧版发布目录仍有 gh.exe 时，请指定全新的输出目录。

## 额度

「资源与状态」里的额度卡沿用原卡位。卡面列出 Codex 各周期剩余比例和独立的 Dot 日额度。悬停或点「详情 ›」查看重置时间与最后成功读取时间，均按 Windows 本地时间显示。详情页可以手动刷新。按 Esc 或点「返回卡片」退出。

- 需要本机已有可用的 Codex CLI 和登录状态。Hub 优先查找本机 OpenAI Codex 安装目录，再从 PATH 查找 codex.exe。通过标准输入输出启动本地 App Server，完成握手后仅请求 `account/rateLimits/read`，随后关闭该子进程。Hub 不读取登录 token，不发起登录、不启动对话、不消耗重置次数。App Server 查询最新数据可能需要联网。
- 剩余比例为 100% 减去 `usedPercent`。周期与重置时间来自各自窗口，不默认固定为 5 小时或 7 天。优先读取 `rateLimitsByLimitId.codex`，兼容旧版单一 `rateLimits`。只接受明确标识为 Dot 的独立日周期，缺少时显示「暂不可用」。
- 卡片页或额度详情页展开时，首次读取后约每 5 分钟刷新，遇到更早的重置时间会提前重读。收起时不发起新请求。查询失败会隐藏旧数值、注明上次成功时间并约一分钟后重试。不在 SQLite 保存额度或原始响应。

接口说明见 [OpenAI Codex App Server](https://developers.openai.com/codex/app-server/)。

## Todoist 待办（试验）

1. 将 `todoist.project.example.json` 复制成不跟踪的 `todoist.project.json`，填写 Todoist 稳定项目 ID 和仓库 `OWNER/REPO`。源码版在项目根目录放配置；便携版放在启动脚本旁或 App 目录，也可通过 `HUB_TODOIST_CONFIG` 指向本机非仓库配置。
2. 打开「项目待办」，在密码框输入 Todoist API 令牌，点「开始同步」。令牌仅在当前同步会话使用，停止后需重新输入。留空则使用已有的 `HUB_TODOIST_TOKEN` 环境变量。不要把凭据写进配置、代码、命令记录或聊天。每次启动默认关闭；停止会隐藏数据，但不会撤销已发往服务的修改。
3. 启用后，面板可见时约每两分钟检查一次，收起期间暂停，下次展开时按需续传。使用 Todoist 的 Sync API 游标；接口返回账号任务增量，Hub 只展示及缓存所选项目的未完成任务。不保存其他项目、凭据或整个响应。首次联测宜用仅存放测试任务的账号。
4. Hub 可新增和完成任务；Codex 可用仓库内的 `edge-hub-todoist` Skill 操作同一个项目。任务使用 Todoist ID，GitHub Issue 用规范链接关联。不承诺实时推送或墙钟提醒。
5. 停用时先点「停止同步」，退出后移除本机环境变量和项目映射，并在 Todoist 端撤销授权或轮换密钥。停止仅隐藏缓存。服务返回 401/403 后 Hub 会清除当前布局内的待办缓存与游标。
6. 已在私人测试项目实测 Hub 与项目级 Skill 双向新增、读回、完成及 Skill 改名后的增量刷新。删除、重启续传与离线恢复仅通过模拟服务测试。若 Todoist 拒绝授权或邮箱未验证，需在 Todoist 处理，不应重试写操作；SQLite 保存上次成功读取的项目缓存。若新增请求未收到确认，Hub 会保留命令 ID、时间和带密钥的草稿摘要，用于 14 天内手动重试去重。不会自动补发。详见[断线恢复与重试](docs/todoist-live.md)。

开始同步后，面板显示本次目标项目和仓库。点击新增时即确定标题和 Issue，提交期间可继续编辑下一条。目标映射或凭据变化时，Hub 会停止同步并保留草稿，重新连接后请核对目标再提交。

缓存和游标按凭据、项目与仓库隔离。布局中存储以令牌为密钥、以项目和仓库为输入的 HMAC-SHA256 摘要，不保存令牌。原凭据可以离线查看已缓存的任务。更换令牌、变更映射或首次从旧版升级时，需要联网完成一次全量读取。

## 应用与窗口

点面板顶部「窗口」查看运行中的应用，区别当前应用和其他可切换窗口，显示窗口数。单窗口应用直接切换；多窗口应用展开标题列表，标记当前窗口或已最小化，可选择具体窗口。横向宽栏自动并列卡片，窄栏单列。不会替换系统任务栏，不提供结束进程，不保存窗口标题；Windows 不允许切换时会提示。

视觉参考 [OpenTaskbar](https://github.com/alztrk/opentaskbar) 的紧凑任务栏分组，不引入其代码或素材。「进程」仍是单独的只读资源查看。

## 系统状态

在「资源与状态」分区找到「系统状态」，旧布局会保留原来的卡位。卡面显示本机 CPU、物理内存和 GPU 用量。点「进程」或右箭头可在原面板内查看只读任务管理器。拖动卡片其他区域仍可排序、跨区。

- 输入进程名或 PID 筛选。点击进程、CPU、内存或 GPU 列头排序，再点一次反向排序。「暂停」只冻结视图，点「继续」恢复采样。按 Esc 或点「返回卡片」退出详情。
- 展开时约每两秒采样，收起后暂停。首次采样及长时间收起后需等待下一次采样才能得到区间使用率。只有进入详情页才枚举进程。不读命令行、窗口标题或文件内容，不保存进程列表，不提供结束进程或修改优先级操作。
- CPU 为整机忙碌时间比例，进程按整机逻辑处理器总量归一化。总内存为物理内存减去可用量，进程内存为工作集（M 为 MiB，G 为 GiB），共享页可能在多个进程出现。GPU 取最忙引擎的使用率，分进程显示该进程占用最高的引擎。不同采样时段及统计口径可能与 Windows 任务管理器略有差异。
- 「…」表示等待采样，「—」表示没有可读样本，例如进程未提供 GPU 计数器、驱动不支持或权限受限。无需账号、管理员权限或额外监控软件。

采样接口参考 [GetSystemTimes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes)、[Process V2](https://learn.microsoft.com/en-us/windows/win32/perfctrs/handling-duplicate-instance-names) 与 [PDH 计数器数组](https://learn.microsoft.com/en-us/windows/win32/api/pdh/nf-pdh-pdhgetformattedcounterarrayw)。

## 通知试用

点应用卡片定位到该来源。点消息正文进入详情，在 Hub 标为已读。点「标为已读」可留在列表。消息消失时详情会提示，不会跳到相邻消息。右键空白处、Esc 和「返回」沿访问路径退一级。编辑框与已有右键菜单优先。首次提示点「知道了」后不再重复，可在通知设置的「使用说明」重看。自检位于「测试与诊断」。

- **直接试用**。在便携 EXE 右上角点「通知演示」，初始有 QQ 两条、日历一条。可设为已读、静音 1 小时或持续关闭。在同一页点「恢复显示」可立即撤销规则。点「返回」、按 Esc 或在无独立菜单的区域右键返回上一级。便携入口不会请求通知权限。
- **MSIX 构件**。`artifacts\release-0.5.5\EdgeNotificationHub-0.5.5-x64-unsigned.msix` 未签名，不能直接作为受信任安装包试用。本地测试可在构建后运行 `./packaging/Sign-LocalTest.ps1 -OutputRoot $out` 生成单独的签名副本。脚本不自动授信或安装。见 [签名安装与自检](docs/windows-notification-test.md)。

1. 从开始菜单启动已签名安装的 Edge Notification Hub。打开「通知」可查看监听状态。未授权时不会自动请求，已有授权且未手动停止时自动恢复。在「设置 → 通知与集成 → Windows 通知」点击「开启只读监听」才请求 Windows 授权。拒绝或关闭提示后应停止读取，不自动重试。
2. 在隔离测试账户允许访问，由两个测试应用各发送带唯一测试编号的合成 Toast，等待约 5 秒。检查来源、消息、计数及连续刷新无重复。系统通知中心清除一条测试消息后，Hub 应同步减少。
3. 在 Hub 静音一个来源、持续关闭另一个来源，确认 Windows 通知中心仍保留测试消息。点「停止监听」后重启，监听应保持关闭，规则仍可恢复。重新开启后检查静音到期。在隔离环境撤权后，下一轮检查应移除消息并显示撤权提示。

**范围与隐私**。Windows 提供的应用标识 AUMID 用于分组，每个有可见消息的应用一张卡。缺少标识就跳过，缺少标准文本只显示占位。暂不从标题猜测 QQ 群名。每次读取当前 Toast 快照，按应用与通知 ID 去重。角标统计活动列表中的未读消息。静音和关闭只隐藏 Hub 卡片、正文和角标，到期恢复仍在系统列表里的消息。

SQLite 保存卡位的应用标识摘要、过滤规则对应的应用名、到期时间和已读移除偏好。消息原文仅在内存中使用，停止、撤权或退出时清除。进程内保留单条已读的身份摘要，防止刷新或重新授权后重复出现。退出后清除摘要，重启按系统现状读取，不补删历史通知。Hub 不记录或上传原文。演示与真实来源的规则相互独立。

布局数据库被占用时，停止监听、清除未授权任务缓存和关闭已读移除会立即生效，并在数据库旁分别写入空的 `.edgehub-stop.pending`、`.edgehub-clear.pending` 或 `.edgehub-no-read-removal.pending` 文件。重启时优先应用这些标记，写入成功后自动移除。若目录也不可写，页脚会提示重启后可能失效。请恢复写入权限并等待提示消失。

使用 PowerShell 7 在项目根目录重建便携版和未签名包，或单独检查现有包。打包使用 NuGet 还原的微软 MakeAppx，无安装或签名步骤。

```powershell
$env:NUGET_PACKAGES = Join-Path (Get-Location) '.nuget'
$out = Join-Path (Get-Location) 'artifacts/release-0.5.5'
.\packaging\Publish.ps1 -OutputRoot $out
.\packaging\Verify.ps1 -OutputRoot $out
.\packaging\New-SimplePortableZip.ps1 -OutputRoot $out
```

实现参考 [微软通知监听指南](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener) 和 [MSIX 桌面应用清单](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-manual-conversion)。

便携 ZIP 脚本会使用同一输出目录的未签名 MSIX，逐一比对文件路径和 SHA-256。多余、缺失或内容不同的文件都会中止打包。目录有遗留文件时，换用新的 `-OutputRoot` 重新发布。

在 Windows x64 上执行 `dotnet run --project ./checks/EdgeNotificationHub.Checks -c Release` 运行应用检查。追加 `-- --updates` 可单独检查版本比较、下载限制、提醒与独立布局中的 WPF 入口。使用 PowerShell 7 执行 `./checks/PortableZipChecks.ps1` 运行独立的 ZIP 回归检查，测试只使用临时目录和模拟包。

## 配色

在面板底部点「设置」→「主题与强调色」，可选择跟随 Windows、浅色或深色，并选预设强调色或填入 #RRGGBB。更改立即预览；保存后在下次启动恢复，取消不会覆盖原设置。「恢复默认」回到跟随系统和默认强调色，再点保存。强调色会针对背景微调明暗，Windows 高对比度开启时优先使用系统配色。

面板使用 .NET 10 自带的 WPF Fluent 主题。默认浮动尺寸为 544 × 412 DIP，四张工作卡并排显示，贴到左右两侧时自动切换为紧凑列表。手动设置的卡片尺寸优先。

## 操作

- 拖动面板标题到目标显示器的上、下、左、右边缘后松开。窄竖栏默认 320 × 592 DIP，矮横栏默认 780 × 258 DIP。移出约 650 毫秒后收起，鼠标碰到 Hub 贴屏那条边的任意位置即可展开。16 × 2 DIP 的短线只作提示；感应范围跟随 Hub 的位置与尺寸，不覆盖整条屏幕边缘，也不拦截其他窗口点击；展开和收起沿贴边方向滑动，跟随 Windows 动画设置。面板按目标屏幕的工作区定位。有任务栏占用工作区时，请在工作区与任务栏的交界处找细条。
- 默认按 `Ctrl+Alt+Space` 呼出面板。进入「设置」的快捷键区域点「录入快捷键」并按下实际键位，也可输入组合。Esc 或移开焦点取消正在进行的录入，点「取消」撤回草稿。「恢复默认」填入默认组合，点击「保存快捷键」才应用，并选按下或松开触发。松开模式下，按住主键期间另按别的键会取消触发；长按不连发。保存遇到占用时保留原组合。普通打字键须带修饰键；Fn 通常没有 Windows 可识别的按键事件，录不到时可改选 F13 等可识别按键。松开监听不记录键入内容。
- 在「设置」→「固定、置顶与透明度」中勾选固定展开即可暂停自动隐藏。还可独立设置是否置顶，以及 55%–100% 的窗口不透明度。滑动时即时预览，保存后重启恢复。「解除贴边」回到浮动位置，「退出」关闭程序。
- 展开后，拖动未贴屏的边可调整宽度或高度，拖动可用的角可同时调整两者。浮动窗口支持四边四角。贴边的一侧保持对齐当前屏幕的工作区。窄竖栏、矮横栏和浮动窗口分别记住尺寸，重启后恢复。点击「设置」→「恢复当前窗口尺寸」可恢复当前外形的默认大小。
- 进入「设置」→「卡片与分区」，点击「＋ 新增分区」。直接编辑分区名，按 Enter 或离开输入框保存。删除分区时，卡片移到相邻分区。删除最后一个分区时，卡片移入「未分区」。
- 点击首页的分区标题即可折叠或展开，也可以按 Tab 选中标题后按 Enter 或空格。折叠时仍能看到卡片数，有未读消息时会显示角标。展开后才能拖入卡片。重启后会恢复各分区的展开状态，横竖排的卡片顺序和尺寸保持不变。
- 左键单击卡片直接打开默认内容；右键选中并显示可用操作，不自动打开。按 Esc 可返回原列表位置；键盘 Enter 打开选中卡，菜单键或 Shift+F10 显示操作。
- 拖动卡片右边、底边或右下角调整单卡尺寸。横排和竖排分别记忆，右键「恢复卡片默认尺寸」仅重置当前排列。
- 拖卡面可在同区排序，也可拖到别的分区，包括空白分区。横排和竖排各自记录手动顺序，共用分区归属。跨区时，另一种排列中的该卡放在目标分区末尾。「自动」在窄竖栏使用竖排，在矮横栏使用横排。
- 卡片显示紧凑摘要，悬停可以看详情。横排卡片可以用滚轮或滚动条浏览。矮横栏中的分区并排放置，分区较多时可用面板底部滚动条继续浏览。
- 拔掉面板所在的显示器时，Hub 用同一侧边缘回退到主屏。原显示器恢复且设备标识可识别时，可恢复原先的贴边位置。

## 自定义卡片

进入「设置」底部的扩展区域，选择已信任的独立 EXE。示例、编译方法和安全边界见 [卡片扩展协议](docs/card-extensions.md)。

## 后续接口

`CardContracts.cs` 定义共用的 `HubCard`、`ICardSource`、基于稳定 ID 和同步游标的 `ISharedTaskSource`，以及带版本号的 `ExtensionCards`。由 WPF 统一渲染卡片。

| 接入项 | 后续实现边界 |
| --- | --- |
| Todoist 与 Dot | Hub 和项目级 Codex Skill 共用 Todoist 项目与任务 ID，并关联稳定的仓库和 Issue ID。Hub 按游标增量同步，Skill 定义操作方式。Dot 待验包括关机后读取云端截止项、改期或完成抑制过时提醒、同一截止时间去重。 |
| Windows 通知 | 本地签名安装与启动已验证。真实 Toast、撤权及多来源仍需单独验收。有可靠来源字段后再开放更细分类。 |
| 额度 | Codex App Server 已接入。Dot 独立日额度待有真实来源后验证。 |
| GitHub | 已接入只读通知。待有账号授权与签名安装环境后联测真实 Windows 通知。 |
| 系统 | 内置只读视图已接入。Argus 和 OpenTaskbar 仍为可选的后续入口。 |
| 扩展 | 已可以手动选择可信 EXE，通过 [v1 协议和示例](docs/card-extensions.md) 添加或刷新卡片。 |
| 主题 | 已支持跟随系统、浅色、深色和自定义强调色。 |

见 [验收结果](ACCEPTANCE.md) 和 [第三方许可](THIRD-PARTY-NOTICES.md)。
