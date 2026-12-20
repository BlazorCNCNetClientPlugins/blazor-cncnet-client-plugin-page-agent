using CnCNetClient.Plugin.Abstractions;

using Microsoft.Extensions.DependencyInjection;

namespace PageAgentPlugin;

/// <summary>
/// Page Agent 插件入口：把 page-agent（纯前端 GUI Agent）接进客户端，
/// 设置页「组件」分区末尾追加配置卡片，界面上的悬浮球由 page-agent.js 挂到 document.body。
/// </summary>
public sealed class PageAgentPluginEntry : ICncNetPlugin
{
    public string Id => "page-agent";

    public string Name => "Page Agent";

    /// <summary>
    /// 只用到契约 2 的成员（ContributeSlot / IPluginContext），声明 2 以兼容仍在契约 2 的宿主。
    /// </summary>
    public int ApiVersion => 2;

    public void RegisterServices(IPluginContext context)
    {
        // 配置读写插件目录下的 settings.ini（apiKey 明文，仅本机可读）
        context.Services.AddSingleton(new Services.AgentSettingsStore(context.PluginDirectory));
        // 本地中继：绕开供应商未开放 CORS 导致浏览器无法直连的问题
        context.Services.AddSingleton<Services.LocalRelay>();
    }

    public void RegisterUi(IPluginUiRegistrar ui)
    {
        // 设置页「组件」分区末尾：apiKey / endpoint / model / 执行模式等配置
        ui.ContributeSlot("page.settings.components", typeof(Components.PageAgentSettings));
        // 全局顶栏：不产 DOM 的宿主，负责把配置推给 page-agent.js
        ui.ContributeSlot("layout.topbar", typeof(Components.PageAgentHost));
    }
}
