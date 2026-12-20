namespace PageAgentPlugin.Services;

/// <summary>
/// 插件配置模型，与插件目录下 <c>settings.ini</c> 的 <c>[PageAgent]</c> 节一一对应。
/// </summary>
public sealed class AgentSettings
{
    /// <summary>是否启用悬浮球与对话入口。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>OpenAI 兼容接口地址（baseURL，不含 /chat/completions）。</summary>
    public string Endpoint { get; set; } = "https://dashscope.aliyuncs.com/compatible-mode/v1";

    /// <summary>接口密钥。</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>模型名。</summary>
    public string Model { get; set; } = "qwen-plus";

    /// <summary>Agent 工作语言：zh-CN / en-US。</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>执行模式：confirm = 每个动作需确认；auto = 全自动。</summary>
    public string Mode { get; set; } = "confirm";

    /// <summary>单次任务的最大步数（1–60）。</summary>
    public int MaxSteps { get; set; } = 25;

    /// <summary>追加给 Agent 的系统指令（可空）。</summary>
    public string Instruction { get; set; } = string.Empty;

    /// <summary>page-agent 脚本地址；留空时优先加载插件自带的 vendor/page-agent.iife.js，再回退 CDN 镜像。</summary>
    public string LibUrl { get; set; } = string.Empty;

    /// <summary>
    /// 自定义请求头，每行一条 <c>Name: Value</c>；用于网关要求的额外头（会话 ID、组织 ID 等）。
    /// 多行在 settings.ini 中按 <c>\n</c> 转义保存。
    /// </summary>
    public string Headers { get; set; } = string.Empty;

    public AgentSettings Clone() => (AgentSettings)MemberwiseClone();
}
