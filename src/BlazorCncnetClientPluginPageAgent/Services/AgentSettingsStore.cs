using System.Text;
using System.Text.Json;

namespace PageAgentPlugin.Services;

/// <summary>
/// 读写插件目录下的 <c>settings.ini</c>（唯一配置来源；不做宿主 INI 的读写）。
/// </summary>
public sealed class AgentSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _path;

    public AgentSettingsStore(string pluginDirectory)
        => _path = Path.Combine(pluginDirectory, "settings.ini");

    public string FilePath => _path;

    public AgentSettings Load()
    {
        var settings = new AgentSettings();
        if (!File.Exists(_path))
            return settings;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(_path);
        }
        catch (IOException)
        {
            return settings;
        }

        settings.Enabled = ReadBool(lines, "Enabled", settings.Enabled);
        settings.Endpoint = ReadString(lines, "Endpoint", settings.Endpoint);
        settings.ApiKey = ReadString(lines, "ApiKey", settings.ApiKey);
        settings.Model = ReadString(lines, "Model", settings.Model);
        settings.Language = ReadString(lines, "Language", settings.Language);
        settings.Mode = ReadString(lines, "Mode", settings.Mode);
        settings.MaxSteps = ReadInt(lines, "MaxSteps", settings.MaxSteps);
        settings.Instruction = ReadString(lines, "Instruction", settings.Instruction);
        settings.LibUrl = ReadString(lines, "LibUrl", settings.LibUrl);
        settings.Headers = ReadString(lines, "Headers", settings.Headers).Replace("\\n", "\n");

        if (settings.MaxSteps < 1) settings.MaxSteps = 1;
        if (settings.MaxSteps > 60) settings.MaxSteps = 60;
        if (settings.Mode is not ("confirm" or "auto")) settings.Mode = "confirm";
        if (settings.Language is not ("zh-CN" or "en-US")) settings.Language = "zh-CN";

        return settings;
    }

    public void Save(AgentSettings settings)
    {
        var builder = new StringBuilder();
        builder.AppendLine("; Page Agent 插件配置");
        builder.AppendLine("; 由客户端的「设置 → 组件 → Page Agent」写入，也可手工编辑后重启客户端。");
        builder.AppendLine("; ApiKey 为明文保存，请勿把本文件提交到公开仓库。");
        builder.AppendLine();
        builder.AppendLine("[PageAgent]");
        builder.AppendLine("; 是否启用悬浮球与对话入口");
        builder.AppendLine($"Enabled={(settings.Enabled ? 1 : 0)}");
        builder.AppendLine("; OpenAI 兼容接口基址（不含 /chat/completions）");
        builder.AppendLine($"Endpoint={settings.Endpoint}");
        builder.AppendLine("; 接口密钥");
        builder.AppendLine($"ApiKey={settings.ApiKey}");
        builder.AppendLine("; 模型名");
        builder.AppendLine($"Model={settings.Model}");
        builder.AppendLine("; Agent 工作语言：zh-CN / en-US");
        builder.AppendLine($"Language={settings.Language}");
        builder.AppendLine("; 执行模式：confirm = 每个动作需确认；auto = 全自动");
        builder.AppendLine($"Mode={settings.Mode}");
        builder.AppendLine("; 单次任务最大步数（1-60）");
        builder.AppendLine($"MaxSteps={settings.MaxSteps}");
        builder.AppendLine("; 追加给 Agent 的系统指令（可空，值内换行用 \\n 表示）");
        builder.AppendLine($"Instruction={settings.Instruction.Replace("\r", " ").Replace("\n", "\\n")}");
        builder.AppendLine("; page-agent 脚本地址（留空 = 优先插件自带 vendor/page-agent.iife.js，CDN 兜底）");
        builder.AppendLine($"LibUrl={settings.LibUrl}");
        builder.AppendLine("; 自定义请求头，每行一条 Name: Value（换行用 \\n 表示）");
        builder.AppendLine($"Headers={settings.Headers.Replace("\r", " ").Replace("\n", "\\n")}");

        File.WriteAllText(_path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 序列化成给 page-agent.js 的 JSON。<paramref name="relayUrl"/> 非空时一并下发，
    /// 前端会优先用它当 baseURL，从而绕开供应商的 CORS 限制。
    /// </summary>
    public string ToJson(AgentSettings settings, string? relayUrl = null)
    {
        if (string.IsNullOrWhiteSpace(relayUrl))
            return JsonSerializer.Serialize(settings, JsonOptions);

        var node = JsonSerializer.SerializeToNode(settings, JsonOptions)!.AsObject();
        node["relayUrl"] = relayUrl;
        return node.ToJsonString();
    }

    private static string? ReadRaw(string[] lines, string key)
    {
        bool inSection = false;
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length >= 3 && trimmed[0] == '[' && trimmed[^1] == ']')
            {
                inSection = trimmed[1..^1].Trim().Equals("PageAgent", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection || trimmed.Length == 0 || trimmed[0] is ';' or '#')
                continue;

            int eq = trimmed.IndexOf('=');
            if (eq <= 0)
                continue;

            if (!trimmed[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                continue;

            string value = trimmed[(eq + 1)..].Trim();
            int comment = value.IndexOf(';');
            if (comment >= 0)
                value = value[..comment].TrimEnd();

            return value;
        }

        return null;
    }

    private static string ReadString(string[] lines, string key, string fallback)
        => ReadRaw(lines, key) is { Length: > 0 } value ? value : fallback;

    private static bool ReadBool(string[] lines, string key, bool fallback)
    {
        string? value = ReadRaw(lines, key);
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        return value.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";
    }

    private static int ReadInt(string[] lines, string key, int fallback)
        => int.TryParse(ReadRaw(lines, key), out int value) ? value : fallback;
}
