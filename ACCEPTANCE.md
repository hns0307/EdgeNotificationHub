# Edge Notification Hub 验收

## 0.5.5 · 合并后的入口与刷新检查

基线 `d97d3119` 已包含 #61–#142 各来源提交。#118 的历史结果仍对应当时的版本，[#142 组合记录](https://github.com/hns0307/EdgeNotificationHub/pull/142) 覆盖后续合入的 23 项改动。复测本候选时请查看 [#143](https://github.com/hns0307/EdgeNotificationHub/pull/143) **当前 head** 的 Windows 与 Setup 两个作业。

| 范围 | 检查入口 | 需要观察的结果 |
|---|---|---|
| 通知列表翻页 | Windows 默认 WPF 检查 | 320 DIP 与 280 DIP，比较完整绑定与分页绑定创建的按钮数。点击首页靠后的来源可跳页。搜索框 PageUp / PageDown 翻页，↓ 只聚焦，清除或切换条件回首页。筛选不显示整组操作，未筛选时本应用全部已读仍涵盖整组、仅在 Hub 生效。 |
| 组合隐私恢复 | Windows 默认检查或 `--notifications` | 真实临时 SQLite 写锁叠加首个恢复文件独占锁。其余三个标记仍写入，重开布局确认停止监听、禁止读后移除、隐藏预览及清除待办，提交后才清理标记。 |
| #41 长会话 | Windows 默认检查或 `--notifications` | 10,241 个合成通知实例，跨过 4,096 条批量已读边界及 64 轮快照缺项。当前快照内仍存在的已读项与最近 4,096 个批量已读标识受保护，单条已读单独保留同样的窗口。仅保留内存摘要，过早退出快照且超出窗口的历史项不保证恢复。检查零授权请求、零移除调用。 |
| 监控采样生命周期 | Windows 默认检查或 `--monitor-lifetime` | 320 DIP WPF 窗口配合可控采样器。反复收起、重新展开、暂停、切到设置、返回和关闭，检查迟到结果及异常不写回、无并发采样，空闲或读取结束后释放计数器。隐藏卡片和折叠分区不采样。 |
| #10 待办关联 | Windows 默认检查或 `--todo` | 旧缓存的完整读取失败时保留任务与重试标识，恢复后识别同仓库评论链接，阻止重复新增，重启使用增量游标。 |
| #39、#41 通知移除 | Windows 默认检查或 `--notifications` | 合成同来源、同 ID、同时间、同预览的通知。原始文本分段或换行改变时，旧菜单不标已读，单条操作不移除替换项，读后移除失败保留本地已读且不重放。缺少绑定时拒绝移除。 |
| #29 与 #13 通知刷新 | Windows 默认检查或 `--notifications` | 合成来源从 512 变为 384 再到 640。已移动的来源回到原分区，仍存在的卡片复用原对象。横竖顺序与尺寸保留，合并的 GitHub 通知没有重复卡片。 |
| #32、#34、#40 安装和便携入口 | Setup 作业 | 升级后从开始菜单打开已安装版，使用 UI Automation 操作设置中的自启开关并核对启动命令（开 → 关 → 开）。另用同名但参数不同的合成启动项复测安装和卸载，确认保留。卸载后，对当前 ZIP 执行 [便携版双启动检查](docs/pending-hardware-and-live-acceptance.md)。检查两条 portable PASS、私有运行时、SQLite 和隐私偏好。 |

这些检查不使用个人账号或系统通知。临时 Windows Server、合成消息和模拟 HTTP 不能替代[真实设备及服务验收](docs/pending-hardware-and-live-acceptance.md)。批量刷新是功能回归，未测量特定设备上的耗时提升。

## 2026-12-27 · Windows x64 组合回归

本轮沿用 0.5.5 内部版本。以下按功能记录本轮检查，历史版本和设备结果见后文。没有替换发行附件。

| 验收项 | 独立 PR | 已核对的行为 |
|---|---|---|
| [#55](https://github.com/hns0307/EdgeNotificationHub/issues/55)、[#57](https://github.com/hns0307/EdgeNotificationHub/issues/57)、[#59](https://github.com/hns0307/EdgeNotificationHub/issues/59) | [#56](https://github.com/hns0307/EdgeNotificationHub/pull/56)、[#58](https://github.com/hns0307/EdgeNotificationHub/pull/58)、[#60](https://github.com/hns0307/EdgeNotificationHub/pull/60) | 分区折叠与未读变化、键盘操作、保存、锁定和迟到手势。320 DIP 下四张工作卡从 236 降至 176 DIP（[96 DPI 运行](https://github.com/hns0307/EdgeNotificationHub/actions/runs/51978511482/job/160709331255)）。 |
| [#84](https://github.com/hns0307/EdgeNotificationHub/issues/84)、[#99](https://github.com/hns0307/EdgeNotificationHub/issues/99) | [#85](https://github.com/hns0307/EdgeNotificationHub/pull/85)、[#100](https://github.com/hns0307/EdgeNotificationHub/pull/100)、[#123](https://github.com/hns0307/EdgeNotificationHub/pull/123) | 逐卡隐藏与恢复、来源隔离、保留槽位和尺寸、隐藏待办卡后的设置入口与返回。 |
| [#86](https://github.com/hns0307/EdgeNotificationHub/issues/86)、[#88](https://github.com/hns0307/EdgeNotificationHub/issues/88)、[#97](https://github.com/hns0307/EdgeNotificationHub/issues/97)、[#101](https://github.com/hns0307/EdgeNotificationHub/issues/101) | [#87](https://github.com/hns0307/EdgeNotificationHub/pull/87)、[#89](https://github.com/hns0307/EdgeNotificationHub/pull/89)、[#98](https://github.com/hns0307/EdgeNotificationHub/pull/98)、[#102](https://github.com/hns0307/EdgeNotificationHub/pull/102)、[#121](https://github.com/hns0307/EdgeNotificationHub/pull/121) | 批量折叠与撤销、菜单键和系统键、跨区移动、分区顺序、区内可见槽位排序、过期命令与锁定。 |
| [#90](https://github.com/hns0307/EdgeNotificationHub/issues/90)、[#92](https://github.com/hns0307/EdgeNotificationHub/issues/92)、[#95](https://github.com/hns0307/EdgeNotificationHub/issues/95)、[#105](https://github.com/hns0307/EdgeNotificationHub/issues/105)、[#116](https://github.com/hns0307/EdgeNotificationHub/issues/116) | [#91](https://github.com/hns0307/EdgeNotificationHub/pull/91)、[#93](https://github.com/hns0307/EdgeNotificationHub/pull/93)、[#96](https://github.com/hns0307/EdgeNotificationHub/pull/96)、[#106](https://github.com/hns0307/EdgeNotificationHub/pull/106)、[#117](https://github.com/hns0307/EdgeNotificationHub/pull/117)、[#126](https://github.com/hns0307/EdgeNotificationHub/pull/126)、[#129](https://github.com/hns0307/EdgeNotificationHub/pull/129) | 设置定位、四档快捷静音、筛选和返回、锁库退出后仍隐藏正文、旧菜单不处理新消息或只改动尾文的消息。 |
| [#103](https://github.com/hns0307/EdgeNotificationHub/issues/103)、[#107](https://github.com/hns0307/EdgeNotificationHub/issues/107)、[#113](https://github.com/hns0307/EdgeNotificationHub/issues/113) | [#104](https://github.com/hns0307/EdgeNotificationHub/pull/104)、[#108](https://github.com/hns0307/EdgeNotificationHub/pull/108)、[#114](https://github.com/hns0307/EdgeNotificationHub/pull/114)、[#122](https://github.com/hns0307/EdgeNotificationHub/pull/122)、[#124](https://github.com/hns0307/EdgeNotificationHub/pull/124)、[#130](https://github.com/hns0307/EdgeNotificationHub/pull/130) | 搜索窗口与过期激活、精确 PID 和部分采样、重开无旧小计、280/320 DIP 指标边界、宽窄切换与选择。 |
| [#109](https://github.com/hns0307/EdgeNotificationHub/issues/109)、[#111](https://github.com/hns0307/EdgeNotificationHub/issues/111) | [#110](https://github.com/hns0307/EdgeNotificationHub/pull/110)、[#112](https://github.com/hns0307/EdgeNotificationHub/pull/112)、[#125](https://github.com/hns0307/EdgeNotificationHub/pull/125) | 扩展输入错误、详情刷新与停止、主题变化时的实际颜色、无效输入和高对比度优先级。 |

组合提交 [`88c06736`](https://github.com/hns0307/EdgeNotificationHub/commit/88c06736dbb9dc0d66e6f8890f296c6acf20dc69) 在本机以 Release、win-x64 构建，编译警告按错误处理。默认检查、独立示例扩展和更新入口检查通过。单屏 120 DPI 下四张工作卡从 236.8 降至 176.0 DIP。有两次按键录入检查因窗口未取得前台焦点而跳过，实体键盘操作仍待验。

检查使用 WPF 控件、临时 SQLite、模拟输入和仓库的示例扩展。消息内容、需要切换的窗口和进程筛选样本均为合成数据。

**[#66](https://github.com/hns0307/EdgeNotificationHub/issues/66) 的分支验证**　[#67](https://github.com/hns0307/EdgeNotificationHub/pull/67) 已为合入 `integration/*` 的 PR 启用 Windows 作业。以 [#80](https://github.com/hns0307/EdgeNotificationHub/pull/80) 为例，`b69979a9bbe8db9de361a059e73447b7bf57bd81` 的[回归用例先失败](https://github.com/hns0307/EdgeNotificationHub/actions/runs/51938986604)，`c6cba44085d51da10b913d99708bfaa066e6fc11` 的[修复后检查通过](https://github.com/hns0307/EdgeNotificationHub/actions/runs/51939158856)。[面向 main 的 #118](https://github.com/hns0307/EdgeNotificationHub/actions/runs/51978511482) 同时通过 Windows 和 Setup。更早没有触发过的提交仍无运行记录。

**真实环境待验**　其余 15 项的测试条件记录在[真机和真实账号验收清单](docs/pending-hardware-and-live-acceptance.md)。其中安装检查在 GitHub 临时 Windows Server 上执行，静默启动检查直接调用已核对的启动命令，没有模拟用户凭据或执行真实注销。

## #40 登录启动开关 · Windows 隔离检查

在 Windows x64 上运行 `dotnet run --project checks/EdgeNotificationHub.Checks -c Release -r win-x64 -- --login`。检查使用临时布局，从 Hub 设置页操作真实 WPF 开关。普通安装版和 MSIX 的启动项响应都由内存模拟，不访问真实启动项。

- 首次打开设置只读取状态。等待 Windows 确认时，开关居中且不可操作。确认后显示实际状态。
- 系统禁用或策略强制开启时，开关不可编辑。核对失败时不显示为已关闭，重新打开设置只读取状态，不重试写入。
- 真实注销再登录、安装升级与卸载、MSIX 安装与系统授权仍需独立验收。

## 0.5.5 后续开发 · 2026-12-19

基线 `63140f9`。Linux 上使用 .NET SDK 10.0.405 按锁文件还原，交叉编译 win-x64 Release 应用及检查项目，0 个警告、0 个错误。用 Linux 原生 SQLite 和 .NET 运行非界面检查，另执行 PowerShell 7 打包回归。以下结果与历史实机记录分开列出。没有发布新版本，也没有覆盖发行附件。

| 议题 | 本轮结果 | 尚需验证或接入 |
|---|---|---|
| #46 | 模拟发布列表验证了版本和修订号排序、预发布筛选、可信附件、失败、限流、重启和稍后提醒。公开 API 实查中，0.5.5 无更新的正式版。模拟本地 0.5.1 并允许预发布时可匹配 0.5.3 的 Setup，未签名 MSIX 无下载入口。未下载附件。 | 独立 WPF 入口检查命令见下文。 |
| #12、#39、#41 | 模拟两条同来源通知，核对默认关闭、单条已读、单独确认、系统划掉、ID 复用、失败和撤权。验证锁库时关闭联动和重启不补删。 | [签名安装、双来源、自检、撤权和系统反向同步](docs/windows-notification-test.md) |
| #42 | 验证本地静音、提前解除、退出期间到期以及同名来源隔离。Windows 监听接口无法控制其他应用的声音和横幅。 | 系统级静音未实现。需在 Windows 对照核实两个来源的横幅、声音与通知中心留存。 |
| #16、#29、#30、#33 | 合成四边、动画、缩放、无主屏标志回退和松开快捷键测试通过。已补单卡尺寸的 WPF 回归。 | [混合 DPI、实体键鼠和显示器拔插](docs/ui-29-31.md) |
| #32、#34、#40 | 自包含交叉发布目录通过文件清单校验。模拟包测试验证私有文件、缺失依赖、许可证和源码或二进制不一致会被拒绝。测试了安装位置和启动项归属判断。 | [干净 Windows 11 安装、跨版本升级、重新登录和卸载](docs/release-0.5.2.md) |
| #13 | 模拟 REST、命令行分页、原始链接和双向去重通过。 | [授权测试收件箱、浏览器和签名 MSIX 联测](docs/github-0.5.3.md) |
| #10 | 模拟 HTTP 与 SQLite 覆盖增量同步、删除、断线后重启、重试同一次新增和凭据失效。 | [获准的测试项目中删除、重启及离线恢复](docs/todoist-live.md) |
| #11、#14 | 仅在模拟输入下验证了提醒时间、重新读取、去重和独立日额度的缺失、冲突与过期处理。 | 尚缺独立运行的 Dot 投递服务和可核实的 Dot 日额度来源。 |

在 Windows 上可运行 `dotnet run --project checks/EdgeNotificationHub.Checks -c Release -- --updates`。该检查使用临时布局和模拟版本列表，验证提示不激活窗口、点击「查看」定位到版本设置，以及缺包时保留发布说明并隐藏下载。完整检查不包含需要真实授权的 `--live-github`、`--live-quota`。

## 0.5.5 · 2026-12-15 · Windows x64

构建提交 `35bdaec`。普通安装包 SHA-256 为 `C55A3497408612F5D217277ED517440EF4918478B1951B7B958DF4EDA77E0B3B`，未签名 MSIX 为 `3DB8C5ACA7D0E94A2AB62F49E285C88B48049FA0490675AFECC9B666A9BB059C`。MSIX 和便携发布目录的 420 个应用文件逐项一致。简洁 ZIP 的额外文件、文件缺失和内容篡改检查通过。

**桌面自动化**。独立布局两次启动发布目录的 EXE，首次提示关闭后跨进程保持隐藏。日常列表无测试按钮，通知设置展开到正确位置，返回恢复原列表。使用 --desktop-edges 在真实双屏测量四边细条，150% 屏为 3×24 像素，200% 屏为 4×32 像素，上下边宽高交换。Windows 前台窗口句柄不变。

**模拟与控件检查**。WPF 宽 285 和 665 DIP 两种窗口验证从设置进入通知、选择同一来源第二条、进入 GitHub 后逐级返回、列表位置恢复、右键菜单与编辑控件优先、首页右键无操作。模拟读取器验证已授权配置无新增权限请求，诊断默认折叠，离开时复位，ID 复用不跳到其他消息。检查应用只加载 WPF 资源，跳过正式用户的启动流程。完整检查通过，其中两项需前台焦点的快捷键录入检查跳过。

| 议题 | 当前边界 |
|---|---|
| #43、#44 | 已实现并完成以上检查。当前版本未做已安装 MSIX 的界面复测或实体鼠标验收。 |
| #41、#42 | 明示仅 Hub 已读和静音，提供系统设置入口。[监听接口](https://learn.microsoft.com/en-us/uwp/api/windows.ui.notifications.management.usernotificationlistener)不提供跨应用已读写回或静音控制。两项系统级联动仍未完成。 |
| #35、#13 | 已验证 API 直连及加密保存。真实分页、跨来源去重和浏览器跳转联测待补。 |
| #39、#40、#12 | 0.5.4 的实测见下文。系统侧手动移除回读、撤权、真实重新登录仍待验收。 |
| #29、#30、#33、#16 | 卡片控件缩放、双屏细条、热键注册有自动化证据。实体操作、快速悬停、物理拔插和真实组合键仍待验收。 |
| #32、#34 | 自包含安装程序已构建。仍需干净 Windows 环境测试升级和首次启动，历史对比见 [包体积记录](docs/release-0.5.2.md)。 |
| #10、#11、#14 | [Todoist 真实双向读写](docs/todoist-live.md)已验证，真实删除和离线续传待补。Dot 云端投递与独立额度仍缺已验证的可用来源。 |

## 0.5.4 · #39 与 #40 · 2026-12-13

**实测通过**。Windows 11 x64 普通版安装程序使用隔离布局测试。初装未创建自启值，桌面自动化切换开关后核对当前用户 Run 中专用值的完整命令。相同版本覆盖重装保留开启，关闭删除，重新开启后卸载清除。确认未留下安装目录、卸载登记或专用启动值。直接调用已安装程序的 --startup 入口，未贴边时隐藏，固定左贴边时只显示细条，两次前台窗口句柄均未改变。再次调用静默退出，手动启动可呼出原实例。普通安装包 SHA-256 为 16A1FC7556F7D8FF5A9EF4B69A4B5846E231FA6F4273E31CC5CBE60541EFFBC5。

**模拟通过**。两条同应用通知分别测试本地已读、未开启移除、静音、单条移除、立即重复、ID 复用、移除请求未生效、异常、系统侧移除、重启重读及撤权。模拟普通版同名外部启动值、系统禁用和 MSIX 禁用状态。完整检查程序与 ZIP 校验测试通过。

**构建验证**。MSIX 清单声明 EdgeHubLogin 默认关闭，启动参数为 --startup。420 个应用文件与便携目录相同。未签名包 SHA-256 为 DF640002449F0B6CC4D54DF585F51B4269B0D71DA892528EED8129CD7EF6B6B7。

**未实测**。真实注销再登录、跨版本普通版升级、系统禁用后真实登录、MSIX 登录启动。Windows 通知中心手动移除后反向同步及真实移除后的重启回读仍待单独验证。

**签名 MSIX 实测通过**。由 0.5.3.1 原位升级至 0.5.4.0，Windows 包状态 Ok。首次启动前核对布局数据库和 GitHub 加密凭据文件哈希，均保持一致。启动后自动恢复监听，未操作登录启动开关。使用同一 Hub 应用发送两条独立编号的自检 Toast。第一条在 Hub 标为已读后，Windows 按两个编号各查到一条。临时开启单条移除并确认第一条，Windows 对应数量变为 0 和 1。下一轮刷新后 Hub 仍只保留第二条，来源显示 1 未读。测试结束已关闭临时移除开关。没有操作其他应用通知。Windows 没有逐条读写已读标记的接口。

## GitHub 通知卡 · 2026-12-12

**实测通过**
Release 编译通过，便携版主程序集与当前 win-x64 构建一致。GitHub CLI 2.107.0 的官方 Windows x64 压缩包 SHA-256 与发布清单匹配，gh.exe 的 Authenticode 签名有效，原 MIT 许可随包保留。空授权环境下运行只读请求返回退出码 4。未签名 MSIX 0.5.0 与便携版 420 个应用文件一致，包 SHA-256 为 `74D4B53EAAB6AAA9B6C1301ED2DAAD6E1B4C2D50913871A1584B6D12A268F969`。

**自动化桌面通过**
从发布目录启动 EXE，使用独立 SQLite 档案。验证 GitHub 卡、通知页入口与公开示例，检查 cli/cli 的一条 Issue 和一条 PR，以及 dotnet/wpf 的一条 Issue，分别指向正确仓库和编号。最终 EXE 复测卡片入口、公开示例、停止、开始读取、未授权提示与重试入口。未发起登录。

**合成测试通过**
检查 GET 参数和分页、刷新间隔、排除已读和不支持的类型、拦截外部主机与仓库不符的链接、同仓库大小写合并、跨页去重、同编号不同仓库、Issue 与 PR 浏览器目标。模拟 GitHub 和 Windows 先后到达，重复项只保留在 GitHub，撤权或停止后 Windows 消息恢复。测试同名标题、孤立编号、多个目标、邮件主题、浏览器链接和聊天转发。待办卡内容与数量不变。原有布局、缩放、通知、额度、系统采样和热键检查通过。

**未验证**
本机 GitHub CLI 没有可用授权，未实测私人收件箱和在线分页。浏览器打开操作通过替代启动器核对传入的 URL，未在用户默认浏览器中实点。Windows 去重使用合成 Toast，未做签名安装后的真实双来源联测。本轮没有重做实体鼠标或四边桌面回归。

试用与可选授权步骤见 [README](README.md#github-通知)。授权并读取后，可对照 GitHub 未读列表中的 Issue、PR 与仓库，再在隔离测试账户验证 Windows 同源消息只计一次。

## 额度卡 · 2026-12-12

**实测通过**
本机 Codex CLI 0.174.0 的 App Server 通过标准输入输出完成握手和 `account/rateLimits/read`。未直接读取登录 token。便携主程序集与 Release win-x64 构建一致，未签名 MSIX 0.4.0 的 418 个应用文件与便携目录匹配。包 SHA-256 为 `A13E7FF509106D2BF5FB11E49955BDD2D60ED866D82356DF4DF5C59543FF9328`。

**桌面自动化通过**
初版收到真实数据后因 WPF 进度条双向绑定只读属性退出。改为单向绑定并重新发布后，从最终 EXE 启动、查看卡面、进入额度详情、刷新、返回和退出均通过。手动刷新后比例和时间均更新。

**合成测试通过**
覆盖握手与请求范围、忽略无关消息、多额度分组、旧版单组、已用转剩余、重置时间单位、独立 Dot 日周期、非 Dot 日周期排除、超时、离线、无 CLI、拒绝响应、过期数据、自动刷新间隔和防止并发刷新。原有布局、缩放、通知、系统状态及 Win32 快捷键检查通过。

**未验证**
未取得真实 Dot 日额度。真实跨周期重置、物理断网和签名安装未实测。本轮没有重复执行四边桌面拖动。可在普通检查命令末尾加 `-- --live-quota` 单独验证本机额度接口。

## 只读系统状态 · 2026-12-12

### 实测通过

- 从现有工程发布便携 EXE 和 `artifacts\EdgeNotificationHub-0.3.0-x64-unsigned.msix`。主程序集与 Release win-x64 构建一致。MakeAppx 打包成功，418 个应用文件与便携版逐一匹配。未签名包 SHA-256 为 `3A2FE47F23B1FD0B4AB28802F3DC342AEB81D3019957DDEF45DC4B8DB16667D0`，保留旧 0.2.0 构件。
- 初始沙箱无法枚举 GPU 计数器。在交互桌面用 Windows 真实采样复跑，系统 CPU 18.6%，物理内存 43.9%，最忙 GPU 引擎 16.79%。这是单次采样值。使用 Process V2 后该轮 323 个进程均有 CPU 读数，23 个有 GPU 引擎样本。确认当前检查进程的工作集和 CPU 可用。未记录用户进程清单。
- 真实 Win32 快捷键注册、占用冲突、保留旧注册与替换检查通过。枚举到主屏 150% 和竖屏 200%。

### 自动化桌面测试通过

- 独立 SQLite 档案从 `artifacts\win-x64\EdgeNotificationHub.exe` 启动。确认「系统状态」显示实时 CPU、内存、GPU，其余便携卡仍标「演示」。点击「进程 ›」，按 Hub 进程名和 PID 片段筛选，检查工作集和实时占用。验证 GPU 与名称排序、暂停、继续和返回。暂停时滚动，恢复刷新后仍在原列表位置。
- 主屏顶部吸附，收起为 174 × 9 像素细条，悬停展开。进程页中拖动内侧手柄，横栏从 1170 × 387 调到 1170 × 501 像素，顶部坐标保持 0。返回后固定，把实时系统卡从「资源与状态」拖到「我的工作」首位。退出重启，贴边、固定、尺寸、分区和横排次序均恢复。
- 保持进程页打开，从顶部拖到左侧，窄栏恢复 480 × 888 像素。拖宽 131 像素后，返回面板并从竖排中的系统卡重新打开进程页。

### 合成测试通过

- 验证多个 GPU、并行引擎、多个进程共用引擎、无有效计数器、CPU 区间边界、缺失值排末尾、正反排序、搜索、无结果、暂停及返回时释放列表。四边贴靠、混合 DPI 缩放、拔屏回退、独立横竖排序、SQLite 往返与合成通知回归均通过。

### 未验证

- 实体鼠标键盘、真实拔屏、其他 GPU 或无计数器的驱动环境、签名安装均未实测。未与 Windows 任务管理器做同一采样时段的数值对照。本轮桌面回归覆盖主屏顶部和左侧，其他方向与竖屏见历史记录。

## Windows 通知阶段 · 2026-12-12

### 实测通过

- 在 Windows 11 x64、.NET SDK 10.0.302 下完成 Release 编译和自包含发布。便携入口为 `artifacts\win-x64\EdgeNotificationHub.exe`。发布的主 DLL 与 win-x64 Release 构建 SHA-256 一致。实机 Win32 热键注册、占用冲突、保留原组合和替换均通过。
- MakeAppx 10.0.26100.9457 成功生成 `artifacts\EdgeNotificationHub-0.2.0-x64-unsigned.msix`，大小 72,076,372 字节，SHA-256 为 `E56F92034143151DA5F0142024EA3A7B9D15A2DB045F97F2BF813A93147C7130`。核对 x64 身份、程序入口、图标、程序包块映射文件及两项能力 `runFullTrust`、`userNotificationListener`。418 个应用文件与便携版逐一比对 SHA-256 相同。未发现数据库、私钥或签名文件。此项只证明包构建和内容校验通过。

### 自动化桌面测试通过

- 用独立档案从最终便携 EXE 实际启动。QQ、日历演示卡共 3 条，标记 QQ 已读后余 1 条。静音 QQ 1 小时、持续关闭日历后两张卡和角标数字消失。重启后仍保留两条规则和静音截止时间。分别恢复后显示 3 条，符合已读状态仅本次有效的约定。通知页没有真实授权入口，打开时不再暴露底下卡片的可操作控件。
- 桌面注入拖动，把 QQ 移到「资源与状态」中额度与系统卡之间。在主屏 150% 左侧贴边，固定并从内侧把窗口加宽 128 像素。重启后保留左侧固定、横排和调整后的尺寸，恢复显示后 QQ 仍在移动后的位置。
- 取消固定，移出后收起。首次快捷键注入被桌面工具拒绝，重新确认窗口和收起状态后复跑，`Ctrl+Alt+Space` 成功呼出。再次收起为 9 × 174 像素细条，悬停后窗口恢复到左侧 608 × 888 像素。测试进程均已退出。

### 合成测试通过

- 注入测试读取器和可控时钟。覆盖默认关闭、拒绝、关闭授权提示、不支持、授权但为空、撤权发生在读取前或期间、停止后丢弃迟到结果、异常不暴露原文。未调用真实系统通知服务。
- 同名不同 AUMID 分开，缺少 AUMID 跳过，相同 ID 跨应用不合并，同一快照及多轮刷新去重，旧 ID 换创建时间重新计未读，移出系统快照后消失。临时静音 59 分钟重启仍有效，第 60 分钟恢复，持续关闭保留到手动恢复。实际 SQLite 往返和文件检查未发现合成通知原文标记。隐藏卡位下拖拽索引通过。
- 四边、混合 DPI、工作区边界、拔屏回退、缩放锚点、独立横竖排序及旧布局兼容检查通过。实际枚举主屏 3840 × 2160 @ 150% 与竖屏 1920 × 3072 @ 200%。

### 未验证

- **未实测**签名安装、包身份启动、Windows 权限弹窗、真实授权或撤权、真实 Toast 到监听器的端到端链路。没有使用获准安装并且无私人通知的隔离环境。未安装包、未信任证书、未读取私人通知、未改系统设置。后续试用步骤见 [README](README.md#通知试用)。
- 实体鼠标、键盘和拔插副屏未实测。本轮桌面操作覆盖主屏左侧，其他方向和竖屏的实机桌面记录见下方历史验收。QQ 群等细分来源缺少可靠字段，未开放。

复跑命令见文末。另可运行 `.\packaging\Verify.ps1` 独立核验现有 MSIX。

## 阶段一历史验收

验收日期为 2026-12-11。验收对象为阶段一紧凑版。环境为 Windows 11 x64（系统构建 26300）、.NET SDK 10.0.302。发布目录自带 .NET 与 Windows Desktop Runtime 10.0.10。测试使用独立 SQLite 布局档案。

## 实测通过

- **便携发布**。Release 发布成功，发布目录的应用程序集与当前 Release 构建一致。从发布目录启动 EXE，检查了五张带「演示」标记的卡片，实际退出并重新启动。发布目录含第三方许可和声明。
- **快捷键冲突**。在同一个 Windows 桌面运行两个验收实例。第二个实例报告 `Ctrl+Alt+Space` 被占用，改为 `Ctrl+Shift+F9` 后注册成功。再次选择占用组合时，界面提示先前组合仍可用。独立 Win32 检查也通过注册、冲突、保留旧注册和释放后重新注册。
- **本地持久化与分区**。创建、改名和删除分区均通过 UI 验证。删除含卡片的分区会迁移卡片。退出并重新启动最终 EXE 后，恢复了固定的左侧窄栏、横排顺序、自定义分区名和卡片归属。再切换为竖排，确认其独立顺序。SQLite 往返检查也验证了布局模式和显示器位置字段。

## 模拟通过

- **四边吸附、固定与解除贴边**。在实际 Windows 桌面注入鼠标输入，观察主屏四边的贴靠状态和窗口坐标。固定后面板保持展开，解除贴边后回到浮动状态。
- **主屏、竖屏与接缝**。在实际 3840 × 2160 主屏和 1920 × 3072 竖屏上注入拖动。主屏验证四边，竖屏验证左右与顶部，接缝两侧互拖后均落在预期屏幕。
- **鼠标移入移出与快捷键呼出**。主屏顶部细条为 174 × 9 像素，悬停后展开为 1170 × 387 像素，前台窗口保持一致。移出后先保持展开，延时检查时恢复为细条。从收起状态注入 `Ctrl+Alt+Space`，再次展开为同尺寸的矮横栏。
- **卡片拖放和排列**。通过桌面输入完成同区排序、跨区拖放和拖入空分区。窄竖栏横排中，拖动只露出一部分的卡片也可以排序。切换横排、竖排时，紧凑栏外形保持原尺寸，两个排列各自保留顺序。注入滚轮输入后可以看到横排原先隐藏的末尾卡片。
- **副屏回退与工作区**。几何检查使用带负坐标、不同 DPI 和底部预留区的合成屏幕数据。移除已选副屏后，解析器选择主屏，按主屏工作区计算面板和细条。

| 展开外形 | 逻辑尺寸 | 主屏 150% | 竖屏 200% |
| --- | --- | --- | --- |
| 左右贴边的窄竖栏 | 320 × 592 DIP | 480 × 888 像素 | 640 × 1184 像素 |
| 上下贴边的矮横栏 | 780 × 258 DIP | 1170 × 387 像素 | 1560 × 516 像素（顶部） |

## 手动调整尺寸验收

### 自动化桌面测试

- 从发布目录启动更新后的 EXE。150% 主屏上验证了左侧窄栏改宽、顶部矮横栏改高与角部同步缩放，以及底栏从内侧上边缘改高。底栏高度扩到 2160 像素时停在工作区顶部，底部仍贴靠原边。
- 200% 竖屏上验证了右栏与顶栏按各自保存的逻辑尺寸展开。右栏宽度扩到 1920 像素时停在工作区左界，右侧仍贴靠双屏接缝。顶栏用角部缩到 1640 × 845 像素，退出并重启 EXE 后恢复到同一位置和尺寸。
- 点击「默认尺寸」后，竖屏顶栏恢复 1560 × 516 像素。随后移回主屏左侧，竖栏仍恢复先前保存的 869 × 1025 像素。
- 取消固定后持续拖动短手柄 1.55 秒，面板保持展开并改为 1019 × 1025 像素。移出后收起为 9 × 174 像素细条。悬停和 `Ctrl+Alt+Space` 都恢复到缩放后的大小。随后重置左栏，回到 480 × 888 像素。
- 解除贴边后复测卡片跨区与同区排序。横排重排后切换竖排，竖排保留自身顺序。

### 合成测试与本地往返

- 四边和浮动窗口的几何检查覆盖单轴与角部、固定锚点、最小尺寸、工作区上限、150%/200% DPI 换算，以及副屏移除回退。SQLite 往返覆盖两种栏形的独立尺寸、单栏形重置及旧布局兼容。

## 未验证

- 实体鼠标和键盘输入未实测。以上拖动、悬停与呼出使用桌面自动化输入，双屏几何来自当前实际桌面。
- 实际拔掉、重插副屏未实测。
- 签名 MSIX、Windows 通知权限和外部服务接入留待后续阶段。旧 WinForms EXE 和通知实验 MSIX 保留在原目录。

## 复跑

在普通 Windows 交互桌面、从项目根目录运行：

```powershell
dotnet run --project .\checks\EdgeNotificationHub.Checks -c Release
```

受限环境首次调用 Win32 快捷键 API 返回 Windows 错误 5。随后同一检查在交互桌面完整通过。WPF 的后台拖放通道拒绝输入后，改用桌面输入，逐项读取窗口状态和布局确认结果。
