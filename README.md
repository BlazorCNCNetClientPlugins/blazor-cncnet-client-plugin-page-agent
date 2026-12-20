# Page Agent 插件（blazor-cncnet-client）

把 [page-agent](https://github.com/alibaba/page-agent)（阿里开源的纯前端 GUI Agent）接进客户端：
用一句自然语言让 AI 操作界面——点按钮、填输入框、选下拉、翻页面。

- 右下角**悬浮球**是对话入口，对话面板复用 page-agent 自带 UI
- 配置项在 **设置 → 组件 → PAGE AGENT**：接口地址、模型、API Key、执行模式等
- 配置写在插件目录的 `settings.ini`，不进宿主 INI
- 两种执行模式：`confirm`（动作前弹确认条）/ `auto`（全自动）

## 安装

1. 把 `PageAgentPlugin.dll`、`plugin.ini`、`page-agent.css`、`page-agent.js` 和 `vendor/` 目录
   一起放进 `游戏根目录/Plugins/page-agent/`
2. `Resources/ClientDefinitions.ini` 追加：

   ```ini
   [Plugins]
   page-agent=Plugins/page-agent
   ```

3. 重启客户端，日志应出现
   `插件已加载：page-agent（Page Agent）ApiVersion=2`

## 配置

首次打开设置页会显示默认值，点「保存配置」后生成 `Plugins/page-agent/settings.ini`：

```ini
[PageAgent]
; 是否启用悬浮球与对话入口
Enabled=1
; OpenAI 兼容接口基址（不含 /chat/completions）
Endpoint=https://dashscope.aliyuncs.com/compatible-mode/v1
; 接口密钥（明文保存，仅本机可读）
ApiKey=
; 模型名
Model=qwen-plus
; Agent 工作语言：zh-CN / en-US
Language=zh-CN
; 执行模式：confirm = 每个动作需确认；auto = 全自动
Mode=confirm
; 单次任务最大步数（1-60）
MaxSteps=25
; 追加给 Agent 的系统指令（可空）
Instruction=
; page-agent 脚本地址（留空使用内置 CDN 镜像链）
LibUrl=
; 自定义请求头，每行一条 Name: Value（换行用 \n 表示）
Headers=
```

常见的 OpenAI 兼容服务都能用（DashScope 兼容模式、DeepSeek、OpenAI、各类中转）。
Agent 需要支持 tool / function calling 的模型。

### 执行模式

| 模式 | 行为 |
|---|---|
| `confirm`（默认） | `click_element_by_index` / `input_text` / `select_dropdown_option` / `execute_javascript` 执行前弹出确认条，可「允许 / 拒绝」；拒绝会作为动作结果回给模型，让它换方案而不是直接中断 |
| `auto` | 不做拦截，指令下达后连续执行到结束 |

`done` / `wait` / `scroll` / `ask_user` 不拦截。

## 依赖与网络

- page-agent **已随插件内置**：`vendor/page-agent.iife.js`（v1.12.4，MIT，228KB），
  运行时优先加载本地副本，不需要联网拉库
- 本地副本缺失或被删时自动回退 CDN 镜像：`cdn.jsdelivr.net` → `registry.npmmirror.com`
- `LibUrl` 留空即按上面的顺序；填了就只用你指定的地址（可以是相对路径，如 `Plugins/page-agent/vendor/page-agent.iife.js`）
- 模型请求默认由页面内 `fetch` 发往 `Endpoint`；若供应商不开放 CORS（例如 `https://opencode.ai/zen/go/v1`），
  浏览器会直接拒绝并报 `Network request failed`。此时插件会自动改走**内置本地中继**：
  在 `127.0.0.1` 上起一个只服务本机的小代理（宽松 CORS 头 + 原样转发），请求路径与响应流式透传，
  监听端口每次启动随机分配，不对外暴露
- 设置页「测试」按钮会发一次**不带 Key** 的 JSON POST（真实触发 CORS 预检），
  可直接判断某个接口能否被浏览器直连

## 隐私

- 每次任务会把当前页面的**简化 DOM 文本**发给模型，其中可能含昵称、房间名、聊天内容
- `ApiKey` 明文存放在 `settings.ini`，请勿把该文件提交到公开仓库

## 构建

```powershell
dotnet build src/BlazorCncnetClientPluginPageAgent/BlazorCncnetClientPluginPageAgent.csproj -c Release
```

默认从 `.testrun/ClientApp` 引用 `CnCNetClient.Plugin.Abstractions.dll`（`<Private>false</Private>`，不复制）。
换宿主目录：

```powershell
dotnet build ... -c Release -p:CncNetClientDir="F:\cw202b\CWBlazorClient\ClientApp"
```

产物在 `src/BlazorCncnetClientPluginPageAgent/bin/Release/net10.0/`，把 4 个文件复制到插件目录即可。

## 许可证

本插件自身代码随宿主项目；运行时加载的 page-agent 为 MIT 许可，版权归 Alibaba Group 与项目作者所有。
