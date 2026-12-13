# 2026-12-13 本地验证

基线 0cfa0f4，合入 PR 26 的 994e9e1，保留扩展卡。仅限本地审阅，包沿用项目内部版本号。没有推送、安装、签名、发送通知或写入真实任务。

运行 dotnet run --project checks/EdgeNotificationHub.Checks -c Release，再分别运行 packaging/Publish.ps1、packaging/Verify.ps1、packaging/New-SimplePortableZip.ps1 -OutputZip artifacts/Hub-open-issues-x64.zip。不要用 Select-Object 截断 Verify 的 Format-List 输出。检查套件通过。解压后用启动 Hub.cmd --profile smoke.db 打开，首次 5 秒取窗口句柄过早，复查同一进程确认项目待办默认关闭、GitHub 与扩展入口可见，点击退出成功。

| Issue | 已验证 | 缺口 |
|---|---|---|
| #10 | 模拟 Sync API 与真实 SQLite，项目过滤、增改完成删除、重启续传、离线恢复、关联防重、无效游标、拒绝授权清缓存 | 未配置测试凭据，未联测真实 Skill 与 Hub |
| #11 | examples/DotReminderPolicy.cs 仅由检查工程引用。模拟到期前重读、改期、完成、删除、移出、日期型跳过、时区等价与同一时刻去重 | 需独立云端执行器、明确时区的 Todoist 数据与支持持久幂等投递的 Dot 接口。未部署、未送达 |
| #12 | 未签名 x64 MSIX 清单、权限、入口与 421 个程序文件一致，合成 Toast 规则通过 | 未获隔离签名安装环境，真实授权、撤权及 Toast 未实测 |
| #13 | 模拟分页、Issue/PR 链接、两种到达顺序去重、同名不同仓库或编号、停止后恢复 | 私人测试收件箱和真实双来源未实测 |
| #14 | 12:39 +08:00 本机 --live-quota 返回 Dot available=False。独立日额度与过期回退模拟通过 | 未确认独立正式来源，保留暂不可用 |
| #16 | 识别 3840×2160 150% 主屏及左侧 1920×3072 200% 竖屏，Win32 热键注册冲突与 WPF 命中检查通过。四边拔插回退和重接为模拟 | 实体键鼠、跨屏拖动、物理拔插未实测 |

ZIP SHA256 29F9EE0610BF1615493F846DE359B7B6B608E65BDF7587ED1307B3BF298E6468

未签名 MSIX SHA256 761D5F14F8C7F2646F61D830908D26FE8A53388929FA69327B97772C66FA1C5D

后续按 [真机验收清单](pending-hardware-and-live-acceptance.md) 逐项补测。
