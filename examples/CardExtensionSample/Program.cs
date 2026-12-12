using System.Text;
using System.Text.Json;

if (args is not ["--hub-card-v1"]) return 1;
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.Write(JsonSerializer.Serialize(new
{
    protocolVersion = 1,
    cards = new[]
    {
        new
        {
            id = "sample-clock",
            title = "示例卡片",
            summary = $"本地时间 {DateTime.Now:HH:mm:ss}",
            lines = new[] { new { label = "来源", value = "本机独立扩展 · 无网络访问" } }
        }
    }
}));
return 0;
