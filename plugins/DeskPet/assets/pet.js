/* DeskPet 行为核心：换肤（形象随选中模型）、小动作状态机、聊天气泡。
   所有宿主交互走 window.sideDesk 桥（aiInfo / aiChat / getConfig / setConfig），
   桥不存在（旧宿主）或调用失败时优雅降级：宠物照常卖萌，只是不感知模型。 */
(function () {
  'use strict';

  // ---------- 多语言（内嵌词典，按 ?lang= 与 languageChanged 事件选词） ----------
  var LANG = (new URLSearchParams(location.search).get('lang') || 'zh-CN');
  var DICT = {
    'zh-CN': {
      defaultName: '毛球',
      greeting: '嗨，我在哦～点我一下试试？',
      quips: ['喵？', '嘿嘿～', '在呢在呢！', '摸摸头～', '今天也要加油鸭！', 'zzz…啊？我醒着呢！', '你瞅啥～', '陪我玩会儿嘛'],
      morphed: '变身！我现在是 {model} 的样子啦',
      thinking: '…',
      needKey: '我还不会说话：请先在 设置 → 大模型 里配置 API 密钥哦',
      needKeyShort: '先去 设置 → 大模型 配置密钥才能聊天',
      chatError: '呜…刚才走神了（{reason}），再试一次？',
      unknownModel: '还没感知到模型',
      chatPlaceholder: '跟我说点什么…',
      sendLabel: '发送',
      tooLong: '这条太长啦，短一点我再回你～',
      prompt: '你是 SideDesk 桌宠「{name}」，一只住在用户桌面侧边栏里的小生物。用中文回复：口语化、简短（一般不超过 80 字）、亲切俏皮，可以适量用颜文字，不要用 Markdown 标记。',
    },
    'en': {
      defaultName: 'Mochi',
      greeting: 'Hi there! Tap me and see~',
      quips: ['Meow?', 'Hehe~', 'Right here!', 'Head pats, please!', 'You got this!', 'zZz… huh, I am awake!', 'Wanna play?'],
      morphed: 'Transform! I now look like {model}',
      thinking: '…',
      needKey: 'I cannot talk yet: configure an API key in Settings → AI Model first',
      needKeyShort: 'Set an API key in Settings → AI Model to chat',
      chatError: 'Oops, I zoned out ({reason}). Try again?',
      unknownModel: 'No model detected yet',
      chatPlaceholder: 'Say something…',
      sendLabel: 'Send',
      tooLong: 'That is a bit long — try something shorter?',
      prompt: 'You are {name}, the SideDesk desk pet living in the user\'s desktop sidebar. Reply in English: casual, short (a couple of sentences), playful and warm; no Markdown.',
    },
  };
  function t(key) {
    var d = DICT[LANG] || DICT[LANG.toLowerCase()] || DICT['zh-CN'];
    if (d[key] != null) return d[key];
    if (LANG && LANG.indexOf('-') > 0) {
      var shortDict = DICT[LANG.split('-')[0]];
      if (shortDict && shortDict[key] != null) return shortDict[key];
    }
    return DICT['zh-CN'][key] != null ? DICT['zh-CN'][key] : key;
  }

  // ---------- 状态 ----------
  var cfg = { petName: '', skinMode: 'auto', lockedSkin: '', chatLog: [] };
  var ai = { providerId: '', providerName: '', modelId: '', hasKey: false, available: true };
  var busy = false;          // 正在等 AI 回复
  var mood = 'normal';       // normal | happy | sleep
  var lastInteract = Date.now();
  var bubbleTimer = 0;
  var blinkTimer = 0;
  var actTimer = 0;
  var sleepTimer = 0;
  var pollTimer = 0;
  var lastIdentity = '';     // providerId|modelId，变化即变身

  // ---------- DOM ----------
  var $ = function (id) { return document.getElementById(id); };
  var petSvg = $('pet');
  var motion = $('pet-motion');
  var ears = $('ears');
  var bubble = $('bubble');
  var badgeProvider = $('badge-provider');
  var badgeModel = $('badge-model');
  var input = $('chat-input');
  var sendBtn = $('chat-send');

  function petName() { return (cfg.petName || '').trim() || t('defaultName'); }

  // ---------- 气泡 ----------
  function say(text, holdMs) {
    if (!text) return;
    bubble.textContent = text;
    bubble.classList.add('show');
    clearTimeout(bubbleTimer);
    var ms = holdMs || Math.max(2600, text.length * 95);
    bubbleTimer = setTimeout(function () { bubble.classList.remove('show'); }, ms);
  }
  function sayThinking() {
    bubble.innerHTML = '';
    var dots = document.createElement('span');
    dots.className = 'dots';
    for (var i = 0; i < 3; i++) dots.appendChild(document.createElement('i'));
    bubble.appendChild(dots);
    bubble.classList.add('show');
    clearTimeout(bubbleTimer);
  }

  // ---------- 皮肤 ----------
  function applySkin(providerId) {
    var skin = window.DeskPetSkins.resolve(providerId);
    var rootStyle = document.documentElement.style;
    rootStyle.setProperty('--pet-body', skin.body);
    rootStyle.setProperty('--pet-body2', skin.body2);
    rootStyle.setProperty('--pet-belly', skin.belly);
    rootStyle.setProperty('--pet-accent', skin.accent);
    rootStyle.setProperty('--pet-ink', skin.ink);
    ears.innerHTML = window.DeskPetSkins.buildEars(providerId, skin);
  }

  function updateBadge() {
    badgeProvider.textContent = ai.available ? (ai.providerName || '') : t('unknownModel');
    badgeModel.textContent = ai.available && ai.modelId ? ai.modelId : '';
  }

  // ---------- 表情与动作 ----------
  function setMood(next, revertMs) {
    mood = next;
    petSvg.classList.toggle('sleep', next === 'sleep');
    petSvg.classList.toggle('happy', next === 'happy');
    if (next === 'happy' && revertMs) {
      setTimeout(function () { if (mood === 'happy') setMood('normal'); }, revertMs);
    }
  }

  function pokeBubble() {
    petSvg.classList.remove('bounce');
    void petSvg.offsetWidth; // 重启动画
    petSvg.classList.add('bounce');
  }

  function interact() {
    lastInteract = Date.now();
    if (mood === 'sleep') {
      setMood('normal');
      petSvg.classList.remove('excited');
      say(pick(t('quips')));
    }
  }

  function pick(arr) { return arr[Math.floor(Math.random() * arr.length)]; }

  function scheduleBlink() {
    clearTimeout(blinkTimer);
    blinkTimer = setTimeout(function () {
      if (mood === 'normal') {
        petSvg.classList.add('blinking');
        setTimeout(function () { petSvg.classList.remove('blinking'); }, 140);
      }
      scheduleBlink();
    }, 2400 + Math.random() * 2800);
  }

  var MICROS = ['wiggle', 'bounce', 'excited', 'earTwitch'];
  function scheduleMicroAct() {
    clearTimeout(actTimer);
    actTimer = setTimeout(function () {
      if (mood === 'normal' && !busy) {
        var act = pick(MICROS);
        if (act === 'earTwitch') {
          var earGroup = ears;
          earGroup.classList.remove('ear-twitch');
          void earGroup.offsetWidth;
          earGroup.classList.add('ear-twitch');
          setTimeout(function () { earGroup.classList.remove('ear-twitch'); }, 450);
        } else if (act === 'excited') {
          petSvg.classList.add('excited');
          setTimeout(function () { petSvg.classList.remove('excited'); }, 1600);
        } else {
          petSvg.classList.remove(act);
          void petSvg.offsetWidth;
          petSvg.classList.add(act);
          setTimeout(function () { petSvg.classList.remove(act); }, 700);
        }
      }
      scheduleMicroAct();
    }, 7000 + Math.random() * 11000);
  }

  function scheduleSleep() {
    clearTimeout(sleepTimer);
    sleepTimer = setTimeout(function () {
      if (mood === 'normal' && !busy && Date.now() - lastInteract > 90000) {
        setMood('sleep');
      }
      scheduleSleep();
    }, 15000);
  }

  // ---------- 模型感知（轮询 aiInfo；旧宿主无此方法时静默降级） ----------
  function poll() {
    var bridge = window.sideDesk;
    if (!bridge || typeof bridge.aiInfo !== 'function') {
      ai.available = false;
      updateBadge();
      return;
    }
    bridge.aiInfo().then(function (info) {
      if (!info) return;
      ai.available = true;
      ai.providerId = info.providerId || '';
      ai.providerName = info.providerName || '';
      ai.modelId = info.modelId || '';
      ai.hasKey = !!info.hasKey;
      input.placeholder = ai.hasKey ? t('chatPlaceholder') : t('needKeyShort');

      var identity = ai.providerId + '|' + ai.modelId;
      if (cfg.skinMode !== 'lock' && identity !== lastIdentity) {
        var firstTime = lastIdentity === '';
        lastIdentity = identity;
        applySkin(ai.providerId);
        if (!firstTime) {
          interact();
          setMood('happy', 1200);
          petSvg.classList.remove('morph');
          void petSvg.offsetWidth;
          petSvg.classList.add('morph');
          say(t('morphed').replace('{model}', ai.modelId || ai.providerName || ''));
        }
      }
      updateBadge();
    }).catch(function () {
      // unknownMethod（旧宿主）等：不感知模型也不影响卖萌
      ai.available = false;
      updateBadge();
    });
  }

  // ---------- 配置（轮询合并：设置页改动最迟约 12 秒生效） ----------
  function mergeConfig(data) {
    if (!data) return;
    var prevName = cfg.petName;
    cfg.petName = data.petName || '';
    cfg.skinMode = data.skinMode === 'lock' ? 'lock' : 'auto';
    cfg.lockedSkin = data.lockedSkin || '';
    cfg.chatLog = Array.isArray(data.chatLog) ? data.chatLog.slice(-24) : [];

    if (cfg.skinMode === 'lock') {
      lastIdentity = cfg.lockedSkin + '|locked'; // 锁定态不参与变身判定
      applySkin(cfg.lockedSkin);
    } else if (ai.providerId) {
      applySkin(ai.providerId);
    }
    if (prevName !== cfg.petName && !busy) say(pick(t('quips')));
    updateBadge();
  }

  function persist() {
    if (!window.sideDesk) return;
    var copy = {
      petName: cfg.petName,
      skinMode: cfg.skinMode,
      lockedSkin: cfg.lockedSkin,
      chatLog: cfg.chatLog.slice(-24),
    };
    window.sideDesk.setConfig(copy).catch(function () { /* 结构化错误已在宿主侧记录 */ });
  }

  // ---------- 聊天 ----------
  function pushLog(role, content) {
    cfg.chatLog.push({ role: role, content: content });
    if (cfg.chatLog.length > 24) cfg.chatLog = cfg.chatLog.slice(-24);
  }

  function onSendError(code, message) {
    busy = false;
    sendBtn.disabled = false;
    setMood('normal');
    if (code === 'aiNotConfigured') {
      say(t('needKey'), 6000);
    } else {
      var reason = (message || '').slice(0, 60);
      say(t('chatError').replace('{reason}', reason), 5000);
    }
  }

  function send() {
    var text = (input.value || '').trim();
    if (!text || busy) return;
    if (text.length > 2000) { say(t('tooLong')); return; }
    if (!window.sideDesk || typeof window.sideDesk.aiChat !== 'function') {
      say(t('needKey'), 5000);
      return;
    }

    interact();
    input.value = '';
    busy = true;
    sendBtn.disabled = true;
    setMood('normal');
    sayThinking();
    pushLog('user', text);

    var messages = [{ role: 'system', content: t('prompt').replace('{name}', petName()) }];
    var recent = cfg.chatLog.slice(-9, -1); // 不含刚 push 的这条用户消息
    for (var i = 0; i < recent.length; i++) messages.push({ role: recent[i].role, content: recent[i].content });
    messages.push({ role: 'user', content: text });

    window.sideDesk.aiChat({ messages: messages, temperature: 0.9, maxTokens: 1024 })
      .then(function (res) {
        busy = false;
        sendBtn.disabled = false;
        var reply = res && res.content ? String(res.content) : '';
        if (!reply) { onSendError('aiChatFailed', 'empty'); return; }
        pushLog('assistant', reply);
        persist();
        setMood('happy', 1600);
        pokeBubble();
        say(reply.length > 420 ? reply.slice(0, 420) + '…' : reply);
      })
      .catch(function (err) {
        onSendError(err && err.code, err && err.message);
      });
  }

  // ---------- 主题 / 语言 / 事件 ----------
  function applyTheme(themeName) {
    document.documentElement.setAttribute('data-theme', themeName === 'light' ? 'light' : 'dark');
  }
  applyTheme(new URLSearchParams(location.search).get('theme') || 'dark');

  if (window.sideDesk) {
    window.sideDesk.onEvent(function (data, event) {
      if (event === 'themeChanged' && data && data.theme) applyTheme(data.theme);
      if (event === 'languageChanged' && data && data.lang) {
        LANG = data.lang;
        input.placeholder = ai.hasKey ? t('chatPlaceholder') : t('needKeyShort');
        updateBadge();
      }
    });
  }

  // ---------- 接线 ----------
  petSvg.addEventListener('click', function () {
    interact();
    if (busy) return;
    setMood('happy', 1100);
    pokeBubble();
    say(pick(t('quips')));
  });
  sendBtn.addEventListener('click', send);
  input.addEventListener('keydown', function (e) {
    if (e.key === 'Enter') { e.preventDefault(); send(); }
  });
  document.body.addEventListener('pointerdown', interact, true);

  // ---------- 启动 ----------
  applySkin('');
  say(t('greeting'), 4200);
  scheduleBlink();
  scheduleMicroAct();
  scheduleSleep();
  poll();
  if (window.sideDesk) {
    window.sideDesk.getConfig().then(mergeConfig).catch(function () { /* 保留默认配置 */ });
    pollTimer = setInterval(function () {
      poll();
      window.sideDesk.getConfig().then(mergeConfig).catch(function () { /* 下个周期再试 */ });
    }, 12000);
  }
  window.addEventListener('unload', function () {
    clearInterval(pollTimer);
    clearTimeout(blinkTimer); clearTimeout(actTimer); clearTimeout(sleepTimer); clearTimeout(bubbleTimer);
  });
})();
