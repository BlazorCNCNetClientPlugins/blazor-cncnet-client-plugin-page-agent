/* Page Agent 插件前端
 *
 * 职责：
 *  1. 按需加载 page-agent（纯前端 GUI Agent，MIT）的 IIFE 包；
 *  2. 用 settings.ini 里的 endpoint / apiKey / model 建一个 PageAgent 实例；
 *  3. 右下角悬浮球作为对话入口（面板复用 page-agent 自带的 Panel）；
 *  4. confirm 模式下拦截点击/输入/下拉/脚本四类动作，弹确认条后才真正执行。
 *
 * 配置由 C# 通过 window.pageAgentApi.apply(json) 推送，字段名见 AgentSettings.cs。
 * 这里不写任何密钥文件，全部来自宿主推送的 JSON。
 */
(() => {
  'use strict';

  if (window.pageAgentApi) return;

  // page-agent 版本固定，避免 CDN 上漂移的 latest 改变行为
  const LIB_VERSION = '1.12.4';
  const MIRRORS = [
    `https://cdn.jsdelivr.net/npm/page-agent@${LIB_VERSION}/dist/iife/page-agent.demo.js`,
    `https://registry.npmmirror.com/page-agent/${LIB_VERSION}/files/dist/iife/page-agent.demo.js`,
  ];

  // 随插件分发的本地副本（vendor/page-agent.iife.js），优先于 CDN：
  // 插件 Script 以 defer 注入，执行期 document.currentScript 指向本文件，可据此拼出同目录 URL。
  const SELF_BASE = (() => {
    const src = (document.currentScript && document.currentScript.src) || '';
    if (!src) return '';
    try {
      return new URL('.', src).href;
    } catch {
      return '';
    }
  })();
  const LOCAL_LIB = SELF_BASE ? SELF_BASE + 'vendor/page-agent.iife.js' : '';

  // 与 AgentSettings 的默认值保持一致（宿主未推配置时的兜底）
  const DEFAULTS = {
    enabled: true,
    endpoint: 'https://dashscope.aliyuncs.com/compatible-mode/v1',
    apiKey: '',
    model: 'qwen-plus',
    language: 'zh-CN',
    mode: 'confirm',
    maxSteps: 25,
    instruction: '',
    libUrl: '',
    headers: '',
    relayUrl: '',
  };

  // 需要确认的动作（其余 done / wait / scroll / ask_user 放行）
  const GATED_TOOLS = [
    'click_element_by_index',
    'input_text',
    'select_dropdown_option',
    'execute_javascript',
  ];

  const state = {
    cfg: { ...DEFAULTS },
    agent: null,
    libPromise: null,
    ui: null,
  };

  // ---------------- 通用小工具 ----------------

  function clamp(value, min, max) {
    const n = Number.isFinite(value) ? value : min;
    return Math.min(max, Math.max(min, n));
  }

  function truncate(text, limit) {
    const s = String(text == null ? '' : text);
    return s.length > limit ? s.slice(0, limit) + '…' : s;
  }

  function safeJson(value) {
    try {
      return truncate(JSON.stringify(value), 160);
    } catch {
      return String(value);
    }
  }

  let toastTimer = null;
  function toast(message) {
    const ui = ensureUi();
    ui.toast.textContent = message;
    ui.toast.hidden = false;
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
      ui.toast.hidden = true;
    }, 3600);
  }

  // ---------------- DOM ----------------

  function buildUi() {
    // 悬浮球
    const ball = document.createElement('button');
    ball.type = 'button';
    ball.className = 'pa-ball';
    ball.title = 'Page Agent · 自然语言操作客户端';
    ball.textContent = 'AI';
    ball.addEventListener('click', () => {
      void open();
    });

    // 确认条
    const confirm = document.createElement('div');
    confirm.className = 'pa-confirm';
    confirm.hidden = true;
    confirm.innerHTML = [
      '<div class="pa-cf-head">AI 想执行一个动作</div>',
      '<div class="pa-cf-title"></div>',
      '<div class="pa-cf-goal"></div>',
      '<code class="pa-cf-raw"></code>',
      '<div class="pa-cf-actions">',
      '<button type="button" class="pa-btn pa-btn-deny">拒绝</button>',
      '<button type="button" class="pa-btn pa-btn-allow">允许</button>',
      '</div>',
    ].join('');

    // 提示条
    const toastEl = document.createElement('div');
    toastEl.className = 'pa-toast';
    toastEl.hidden = true;

    const root = document.createElement('div');
    root.className = 'pa-root';
    root.appendChild(ball);
    root.appendChild(confirm);
    root.appendChild(toastEl);
    document.body.appendChild(root);

    return {
      root,
      ball,
      confirm,
      toast: toastEl,
      confirmTitle: confirm.querySelector('.pa-cf-title'),
      confirmGoal: confirm.querySelector('.pa-cf-goal'),
      confirmRaw: confirm.querySelector('.pa-cf-raw'),
      allow: confirm.querySelector('.pa-btn-allow'),
      deny: confirm.querySelector('.pa-btn-deny'),
    };
  }

  function ensureUi() {
    if (!state.ui) state.ui = buildUi();
    state.ui.ball.hidden = !state.cfg.enabled;
    return state.ui;
  }

  // ---------------- 脚本加载 ----------------

  function loadScript(url) {
    return new Promise((resolve, reject) => {
      const src = url + (url.indexOf('?') >= 0 ? '&' : '?') + 'autoInit=false';
      const script = document.createElement('script');
      script.src = src;
      script.async = true;
      script.crossOrigin = 'anonymous';
      script.onload = () => resolve();
      script.onerror = () => reject(new Error('无法加载 ' + url));
      document.head.appendChild(script);
    });
  }

  function ensureLib() {
    if (window.PageAgent) return Promise.resolve();
    if (state.libPromise) return state.libPromise;

    // 优先级：设置里指定的地址 > 插件自带副本 > CDN 镜像
    const urls = state.cfg.libUrl
      ? [state.cfg.libUrl]
      : LOCAL_LIB
        ? [LOCAL_LIB, ...MIRRORS]
        : MIRRORS.slice();
    const promise = (async () => {
      let lastError = null;
      for (const url of urls) {
        try {
          await loadScript(url);
          if (window.PageAgent) return;
        } catch (error) {
          lastError = error;
        }
      }
      throw lastError || new Error('page-agent 脚本未就绪');
    })();

    state.libPromise = promise.finally(() => {
      state.libPromise = null;
    });
    return state.libPromise;
  }

  // ---------------- 自定义请求头 ----------------

  // 解析设置里的「每行一条 Name: Value」
  function parseHeaders(text) {
    const result = {};
    String(text || '').split(/\r?\n/).forEach((line) => {
      const index = line.indexOf(':');
      if (index <= 0) return;
      const name = line.slice(0, index).trim();
      const value = line.slice(index + 1).trim();
      if (name && value) result[name] = value;
    });
    return result;
  }

  // 用 customFetch 包一层，把自定义头带到每一次模型请求上
  function withHeaders(extra) {
    return (input, init) => {
      const options = Object.assign({}, init || {});
      const headers = new Headers((init && init.headers) || {});
      Object.keys(extra).forEach((name) => headers.set(name, extra[name]));
      options.headers = headers;
      return fetch(input, options);
    };
  }

  // ---------------- Agent ----------------

  function createAgent() {
    const Ctor = window.PageAgent;
    if (!Ctor) throw new Error('page-agent 未加载');

    const cfg = state.cfg;
    // 优先走插件内置的本地中继：供应商没开 CORS 时浏览器无法直连模型接口
    const baseURL = String(cfg.relayUrl || cfg.endpoint || '').trim().replace(/\/+$/, '');
    const config = {
      model: cfg.model,
      baseURL,
      apiKey: cfg.apiKey,
      language: cfg.language === 'en-US' ? 'en-US' : 'zh-CN',
      maxSteps: clamp(parseInt(cfg.maxSteps, 10) || DEFAULTS.maxSteps, 1, 60),
      stepDelay: 0.4,
    };
    if (cfg.instruction) {
      config.instructions = { system: cfg.instruction };
    }

    const extraHeaders = parseHeaders(cfg.headers);
    if (Object.keys(extraHeaders).length > 0) {
      config.customFetch = withHeaders(extraHeaders);
    }

    const agent = new Ctor(config);
    gateTools(agent);

    // Panel 正常情况下已自行挂载；这里兜底，确保一定在 body 下（不受顶栏 transform 影响）
    const panelRoot = agent.panel && agent.panel.wrapper;
    if (panelRoot && !panelRoot.isConnected) {
      document.body.appendChild(panelRoot);
    }

    return agent;
  }

  function gateTools(agent) {
    const tools = agent && agent.tools;
    if (!tools || typeof tools.get !== 'function' || typeof tools.set !== 'function') return;

    for (const name of GATED_TOOLS) {
      const original = tools.get(name);
      if (!original || typeof original.execute !== 'function') continue;

      tools.set(name, {
        ...original,
        // 注意：page-agent 以 tool.execute.bind(agent) 调用，这里的 this 就是 agent，需用普通函数
        execute: async function (input, ctx) {
          if (state.cfg.mode !== 'confirm') {
            return original.execute.call(this, input, ctx);
          }

          const allowed = await askConfirm(name, input, this, ctx && ctx.signal);
          if (!allowed) {
            return '❌ 用户拒绝了这个操作。不要重复同样的动作；请换一种方式，或直接结束任务并说明原因。';
          }
          return original.execute.call(this, input, ctx);
        },
      });
    }
  }

  function describeAction(tool, input) {
    const index = input && input.index != null ? input.index : '?';
    switch (tool) {
      case 'click_element_by_index':
        return `点击页面元素 #${index}`;
      case 'input_text':
        return `在元素 #${index} 输入「${truncate(input && input.text, 40)}」`;
      case 'select_dropdown_option':
        return `在元素 #${index} 选择「${truncate(input && input.text, 40)}」`;
      case 'execute_javascript':
        return '在页面里执行一段 JavaScript';
      default:
        return tool;
    }
  }

  function lastGoal(agent) {
    const history = (agent && agent.history) || [];
    for (let i = history.length - 1; i >= 0; i--) {
      const event = history[i];
      if (event && event.type === 'step' && event.reflection && event.reflection.next_goal) {
        return String(event.reflection.next_goal);
      }
    }
    return '';
  }

  function askConfirm(tool, input, agent, signal) {
    const ui = ensureUi();
    ui.confirmTitle.textContent = describeAction(tool, input);
    const goal = lastGoal(agent);
    ui.confirmGoal.textContent = goal ? '目标：' + truncate(goal, 80) : '';
    ui.confirmGoal.hidden = !goal;
    ui.confirmRaw.textContent = safeJson(input);
    ui.confirm.hidden = false;

    return new Promise((resolve) => {
      const finish = (allowed) => {
        ui.confirm.hidden = true;
        ui.allow.removeEventListener('click', onAllow);
        ui.deny.removeEventListener('click', onDeny);
        if (signal) signal.removeEventListener('abort', onAbort);
        resolve(allowed);
      };
      const onAllow = () => finish(true);
      const onDeny = () => finish(false);
      const onAbort = () => finish(false);

      ui.allow.addEventListener('click', onAllow);
      ui.deny.addEventListener('click', onDeny);
      if (signal) signal.addEventListener('abort', onAbort, { once: true });
    });
  }

  function disposeAgent() {
    const agent = state.agent;
    state.agent = null;
    if (!agent) return;
    try {
      agent.stop && agent.stop();
    } catch { /* 已结束 */ }
    try {
      agent.panel && agent.panel.dispose && agent.panel.dispose();
    } catch { /* 面板已卸载 */ }
    try {
      agent.dispose && agent.dispose();
    } catch { /* 已释放 */ }
  }

  async function open() {
    const ui = ensureUi();
    const cfg = state.cfg;

    if (!cfg.enabled) {
      toast('Page Agent 已在「设置 → 组件」里关闭');
      return;
    }
    if (!cfg.apiKey) {
      toast('请先在「设置 → 组件 → Page Agent」填写 API Key');
      return;
    }

    try {
      await ensureLib();

      // 面板被用户关闭后会从 DOM 移除，此时 panel.show() 对游离节点无效，
      // 必须丢弃旧实例重建，否则悬浮球看上去「点了没反应」
      const wrapper = state.agent && state.agent.panel && state.agent.panel.wrapper;
      if (!wrapper || !wrapper.isConnected) disposeAgent();

      if (!state.agent) state.agent = createAgent();
      const panel = state.agent.panel;
      if (panel && panel.show) panel.show();
      const input = panel && panel.wrapper ? panel.wrapper.querySelector('input') : null;
      if (input) input.focus();
    } catch (error) {
      toast('加载 page-agent 失败：' + (error && error.message ? error.message : error));
    }
  }

  // ---------------- 连接测试 ----------------

  function clipText(text) {
    const flat = String(text || '').replace(/\s+/g, ' ').trim();
    return flat.length <= 160 ? flat : flat.slice(0, 160) + '…';
  }

  // 用一次不带凭据的 JSON POST 探测：会触发浏览器 CORS 预检，
  // 能真实反映 page-agent 能否直连该接口（GET /models 走不通这条路径，会误判为可用）。
  async function test() {
    const cfg = state.cfg || DEFAULTS;
    const endpoint = String(cfg.endpoint || '').trim().replace(/\/+$/, '');
    const model = String(cfg.model || '').trim();
    const relay = String(cfg.relayUrl || '').trim().replace(/\/+$/, '');
    if (!endpoint) return '测试失败：请先填写接口地址';
    if (!model) return '测试失败：请先填写模型';

    const base = relay || endpoint;
    const viaRelay = relay.length > 0;
    const headers = Object.assign(
      { 'Content-Type': 'application/json' },
      parseHeaders(cfg.headers)
    );
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 15000);
    const started = performance.now();
    try {
      const response = await fetch(base + '/chat/completions', {
        method: 'POST',
        headers,
        body: JSON.stringify({
          model,
          messages: [{ role: 'user', content: 'ping' }],
          max_tokens: 1,
          stream: false,
        }),
        signal: controller.signal,
      });
      const elapsed = Math.round(performance.now() - started);
      const body = await response.text();
      const route = viaRelay ? '经本地中继' : '浏览器直连';

      if (response.ok) {
        return route + '连通 · ' + elapsed + ' ms';
      }
      if (response.status === 401 || response.status === 403) {
        return route + '连通 · ' + elapsed + ' ms · HTTP ' + response.status +
          '（通道没问题，Key 在对话时验证）';
      }
      if (response.status === 502) {
        return '测试失败：本地中继转发失败 · ' + clipText(body);
      }
      return route + '连通 · HTTP ' + response.status + ' · 请求被拒，检查模型名或路径 · ' +
        clipText(body);
    } catch (error) {
      if (error && error.name === 'AbortError') {
        return '测试失败：请求超时（15 秒），检查网络或代理';
      }
      if (error instanceof TypeError) {
        return viaRelay
          ? '测试失败：本地中继不可用，请重启客户端后重试'
          : '测试失败：浏览器无法直连该接口（服务端未开 CORS 跨域）';
      }
      return '测试失败：' + ((error && error.message) || String(error));
    } finally {
      clearTimeout(timer);
    }
  }

  // ---------------- 对外 API（C# 调用）----------------

  function apply(json) {
    let incoming = {};
    try {
      incoming = JSON.parse(json || '{}') || {};
    } catch {
      incoming = {};
    }

    const next = { ...DEFAULTS, ...incoming };
    next.maxSteps = clamp(parseInt(next.maxSteps, 10) || DEFAULTS.maxSteps, 1, 60);
    next.mode = next.mode === 'auto' ? 'auto' : 'confirm';

    const changed = JSON.stringify(next) !== JSON.stringify(state.cfg);
    state.cfg = next;

    const ui = ensureUi();
    ui.ball.hidden = !next.enabled;

    // 配置变了就丢弃旧实例，下次打开按新配置重建
    if (changed) disposeAgent();
    return true;
  }

  window.pageAgentApi = {
    ping() {
      return true;
    },
    apply,
    test,
    open,
    close() {
      const panel = state.agent && state.agent.panel;
      if (panel && panel.hide) panel.hide();
    },
  };

  // 脚本注入时机晚于首帧，C# 可能在 apply 之前就调用 open，这里不主动建 UI，交给首次调用
})();
