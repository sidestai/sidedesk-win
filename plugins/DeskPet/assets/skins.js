/* DeskPet 皮肤表：AI 服务商 → 宠物配色与耳形。
   配色取各家中转 API 品牌的近似主色（原创色值，无第三方资产）；未知/自定义
   provider 走 fallback() 哈希取色，保证任何模型都有一套和谐皮肤。 */
(function (global) {
  'use strict';

  // 耳形构建器：入参为皮肤配色，返回 SVG 内部标记（插入 <g id="ears">）
  var EARS = {
    cat: function (c) {
      return (
        '<path d="M64 88 C50 46 68 30 94 50 C79 59 70 73 64 88 Z" fill="var(--pet-body)" stroke="var(--pet-body2)" stroke-width="2"/>' +
        '<path d="M70 78 C63 56 72 46 86 55 C78 61 73 69 70 78 Z" fill="var(--pet-accent)" opacity="0.85"/>' +
        '<path d="M156 88 C170 46 152 30 126 50 C141 59 150 73 156 88 Z" fill="var(--pet-body)" stroke="var(--pet-body2)" stroke-width="2"/>' +
        '<path d="M150 78 C157 56 148 46 134 55 C142 61 147 69 150 78 Z" fill="var(--pet-accent)" opacity="0.85"/>'
      );
    },
    round: function () {
      return (
        '<circle cx="70" cy="66" r="22" fill="var(--pet-body)" stroke="var(--pet-body2)" stroke-width="2"/>' +
        '<circle cx="70" cy="66" r="11" fill="var(--pet-accent)" opacity="0.85"/>' +
        '<circle cx="150" cy="66" r="22" fill="var(--pet-body)" stroke="var(--pet-body2)" stroke-width="2"/>' +
        '<circle cx="150" cy="66" r="11" fill="var(--pet-accent)" opacity="0.85"/>'
      );
    },
    antenna: function () {
      return (
        '<path d="M110 66 C110 48 108 40 110 30" fill="none" stroke="var(--pet-body2)" stroke-width="5" stroke-linecap="round"/>' +
        '<circle cx="110" cy="26" r="8" fill="var(--pet-accent)" stroke="var(--pet-body2)" stroke-width="2">' +
        '<animate attributeName="r" values="8;9.5;8" dur="2.2s" repeatCount="indefinite"/></circle>'
      );
    },
    tuft: function () {
      return (
        '<path d="M104 62 C98 36 122 26 130 40 C116 36 108 46 112 62 Z" fill="var(--pet-body)" stroke="var(--pet-body2)" stroke-width="2"/>'
      );
    },
  };

  // providerId → 皮肤（body 主体 / body2 渐变深端与描边 / belly 肚皮 / accent 特征色 / ink 五官 / ear 耳形）
  var PROVIDERS = {
    'deepseek':      { body: '#7d9bff', body2: '#4d6bfe', belly: '#eef2ff', accent: '#b3c4ff', ink: '#1d2a52', ear: 'cat' },
    'qwen':          { body: '#a793ff', body2: '#615ced', belly: '#f1eeff', accent: '#d5c9ff', ink: '#2a2354', ear: 'cat' },
    'doubao':        { body: '#ff8f8f', body2: '#f04142', belly: '#fff0ef', accent: '#ffd0d0', ink: '#5a1d1d', ear: 'round' },
    'wenxin':        { body: '#7f8dff', body2: '#2932e1', belly: '#eef0ff', accent: '#c3c9ff', ink: '#181f52', ear: 'cat' },
    'hunyuan':       { body: '#6fa8ff', body2: '#2b7fff', belly: '#eef5ff', accent: '#b9d4ff', ink: '#12294f', ear: 'round' },
    'glm':           { body: '#7fa0ff', body2: '#3859ff', belly: '#edf2ff', accent: '#9fd8ff', ink: '#14204d', ear: 'antenna' },
    'kimi':          { body: '#9b8cff', body2: '#5a4ff3', belly: '#f0eeff', accent: '#ffd166', ink: '#221d4d', ear: 'tuft' },
    'spark':         { body: '#ff9f7a', body2: '#ff6a3d', belly: '#fff3ec', accent: '#ffd28f', ink: '#54230f', ear: 'antenna' },
    'minimax':       { body: '#6fe3c4', body2: '#00c2a8', belly: '#eafff8', accent: '#a7f3e0', ink: '#0e4038', ear: 'round' },
    'mimo':          { body: '#ffa97a', body2: '#ff6900', belly: '#fff4ec', accent: '#ffd9b8', ink: '#4d2508', ear: 'cat' },
    'tencentcloud':  { body: '#6f9dff', body2: '#245bd9', belly: '#eef4ff', accent: '#b9ccff', ink: '#10234d', ear: 'round' },
    'openai':        { body: '#6fd7b5', body2: '#10a37f', belly: '#eafaf4', accent: '#b2ecd9', ink: '#0c382c', ear: 'round' },
    'anthropic':     { body: '#f0a58b', body2: '#d97757', belly: '#fdf3ee', accent: '#f6d3c4', ink: '#4d2317', ear: 'cat' },
    'google':        { body: '#8fb1ff', body2: '#4e8bff', belly: '#f0f5ff', accent: '#ffd166', ink: '#1d2c5e', ear: 'antenna' },
    'xai':           { body: '#aab3c5', body2: '#3a3f4a', belly: '#f2f4f8', accent: '#e2e8f0', ink: '#23272f', ear: 'tuft' },
    'mistral':       { body: '#ffb066', body2: '#ff7000', belly: '#fff5ea', accent: '#ffe0a3', ink: '#4d2b05', ear: 'cat' },
    'cohere':        { body: '#e3a1f0', body2: '#be64e9', belly: '#f9effc', accent: '#f4c9fb', ink: '#41194f', ear: 'round' },
    'groq':          { body: '#ff9f7f', body2: '#f55036', belly: '#fff2ee', accent: '#ffc7b3', ink: '#4d150a', ear: 'tuft' },
    'together':      { body: '#6fa5ff', body2: '#0f6fff', belly: '#eef5ff', accent: '#b9d2ff', ink: '#0c2450', ear: 'round' },
    'perplexity':    { body: '#74d4e8', body2: '#20b8cd', belly: '#ecfbfd', accent: '#b3e9f2', ink: '#0c3d45', ear: 'antenna' },
    'custom':        { body: '#9fb0c9', body2: '#64748b', belly: '#f1f5f9', accent: '#cbd5e1', ink: '#1e293b', ear: 'antenna' },
  };

  var DEFAULT_SKIN = { body: '#8ec5ff', body2: '#5da2ea', belly: '#eaf4ff', accent: '#ffc94d', ink: '#2b3a55', ear: 'cat' };

  // 未知 provider：按 id 哈希出稳定色相，生成一套和谐皮肤
  function fallback(id) {
    var h = 0, s = String(id || '');
    for (var i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) >>> 0;
    var hue = h % 360;
    var ears = ['cat', 'round', 'antenna', 'tuft'];
    return {
      body: 'hsl(' + hue + ', 72%, 78%)',
      body2: 'hsl(' + hue + ', 62%, 54%)',
      belly: 'hsl(' + hue + ', 85%, 95%)',
      accent: 'hsl(' + ((hue + 45) % 360) + ', 80%, 72%)',
      ink: 'hsl(' + hue + ', 45%, 22%)',
      ear: ears[h % ears.length],
    };
  }

  function resolve(providerId) {
    if (providerId && PROVIDERS[providerId]) return PROVIDERS[providerId];
    return fallback(providerId);
  }

  function buildEars(providerId, skin) {
    var style = (skin && skin.ear) || 'cat';
    var builder = EARS[style] || EARS.cat;
    return builder(skin);
  }

  global.DeskPetSkins = {
    DEFAULT: DEFAULT_SKIN,
    PROVIDERS: PROVIDERS,
    resolve: resolve,
    buildEars: buildEars,
  };
})(window);
