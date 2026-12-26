# Hub 卡片扩展协议 v1

Hub 只运行用户通过「设置 → 扩展 → 选择可信扩展」明确选中的本机 EXE，并在运行前确认。它不会扫描目录、打开项目时启动扩展，也不把可执行路径保存在布局里。**这不是沙箱**：扩展以当前 Windows 用户权限运行，只应选可信的程序。

## 构建示例

```powershell
dotnet publish .\examples\CardExtensionSample -c Release -r win-x64 --self-contained true -o .\artifacts\card-extension-example
```

在 Hub 选 `artifacts\card-extension-example\CardExtensionSample.exe`。加载后卡片和内置卡片一样可以拖动和打开；点「扩展 → 刷新」重新运行，点「停止」移除。重开 Hub 需再次选择。使用同一路径和卡片 ID 时保留分区和次序。

在「设置 → 扩展」的卡片列表中取消勾选，可单独隐藏首页卡片。即使全部隐藏，列表仍可用于恢复。隐藏不会停止扩展或阻止手动刷新。停止会清空列表，下次主动选择同一路径后会按稳定 ID 恢复勾选状态。可执行文件路径不同的扩展互不影响。偏好只记录现有命名空间中的卡片 ID，不记录标题或内容。

## 请求与响应

宿主传一个参数 `--hub-card-v1`，关闭 stdin，不传账号、项目任务或通知。默认环境只传递基础 Windows / 临时目录变量。输出一个 UTF-8 JSON 对象，成功退出码为 0。示例：

```json
{
  "protocolVersion": 1,
  "cards": [{
    "id": "sample-clock",
    "title": "示例卡片",
    "summary": "14:30",
    "lines": [{"label": "来源", "value": "本地时间"}]
  }]
}
```

ID 为稳定的小写字母、数字或短横线（最多 40 字符，从字母或数字开始），同一快照不可重复。最多 12 张卡，每张最多 8 行。标题 80、摘要和值 180、行标签 45 字符。不接受 HTML、执行操作或外部链接；Hub 用内置卡片模板呈现纯文本。标准输出超过 64 KiB、非零退出、超时（4 秒）或版本不匹配时，只隐藏该扩展卡并提示；stderr 不保存。关闭或停止会取消正在运行的查询。

版本字段允许未来扩展，但宿主目前只接受 v1。更新卡片沿用原 ID；路径变更相当于另一个扩展。
