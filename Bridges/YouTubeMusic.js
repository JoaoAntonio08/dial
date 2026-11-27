// Dial — ponte dentro da página do YouTube Music.
// Roda só no player oficial (music.youtube.com) dentro do app; não baixa nada.
(() => {
  if (window.top !== window) return;
  if (location.hostname !== 'music.youtube.com') return;
  if (window.__dial) return;

  // Impede o "Sair do site?" do YouTube Music quando o app troca de playlist
  // (registrado antes dos listeners da página, então corta os dela).
  window.addEventListener('beforeunload', (e) => { e.stopImmediatePropagation(); }, true);
  try {
    Object.defineProperty(window, 'onbeforeunload', { configurable: true, get: () => null, set: () => {} });
  } catch (_) {}

  const post = (msg) => { try { window.chrome.webview.postMessage(msg); } catch (_) {} };
  const $ = (s) => document.querySelector(s);
  const player = () => $('#movie_player');
  const video = () => $('video');

  function clickFirst(selectors) {
    for (const s of selectors) {
      const el = $(s);
      if (el) { el.click(); return true; }
    }
    return false;
  }

  function isPlaying() {
    const p = player();
    if (p && typeof p.getPlayerState === 'function') {
      const st = p.getPlayerState();
      if (st === 1 || st === 3) return true;   // tocando / carregando
      if (st === 2 || st === 0 || st === 5) return false;
    }
    const v = video();
    return !!(v && !v.paused && !v.ended);
  }

  function bestArt(md) {
    if (!md || !md.artwork || !md.artwork.length) return '';
    let best = md.artwork[0];
    for (const a of md.artwork) {
      const w = parseInt((a.sizes || '0x0').split('x')[0], 10) || 0;
      const bw = parseInt((best.sizes || '0x0').split('x')[0], 10) || 0;
      if (w > bw) best = a;
    }
    return best.src || '';
  }

  function state() {
    const md = navigator.mediaSession ? navigator.mediaSession.metadata : null;
    const v = video();
    const p = player();
    let volume = -1;
    try { if (p && typeof p.getVolume === 'function') volume = Math.round(p.getVolume()); } catch (_) {}
    let loggedIn = false;
    try { loggedIn = !!(window.ytcfg && ytcfg.get('LOGGED_IN')); } catch (_) {}
    return {
      type: 'state',
      title: md ? (md.title || '') : '',
      artist: md ? (md.artist || '') : '',
      album: md ? (md.album || '') : '',
      art: bestArt(md),
      playing: isPlaying(),
      time: v ? (v.currentTime || 0) : 0,
      duration: v && isFinite(v.duration) ? v.duration : 0,
      volume,
      loggedIn,
      hasPlayer: !!(p || v),
      // diagnóstico: estado bruto do player (-1 não iniciado, 0 fim, 1 tocando, 2 pausa, 3 carregando, 5 parado)
      ps: (() => { try { return p && p.getPlayerState ? p.getPlayerState() : -9; } catch (_) { return -9; } })(),
      ad: !!document.querySelector('#movie_player.ad-showing, .ytmusic-player.ad-showing'),
      vis: document.visibilityState,
      err: (() => { const e = document.querySelector('.ytp-error'); return e && e.offsetParent ? (e.innerText || 'erro').trim().slice(0, 80) : ''; })(),
    };
  }

  // ---------- Autenticação para a API interna (a mesma que o site usa) ----------
  function cookie(name) {
    const m = document.cookie.match(new RegExp('(?:^|;\\s*)' + name.replace(/[-_.]/g, '\\$&') + '=([^;]+)'));
    return m ? decodeURIComponent(m[1]) : '';
  }

  async function sha1hex(text) {
    const buf = await crypto.subtle.digest('SHA-1', new TextEncoder().encode(text));
    return [...new Uint8Array(buf)].map(b => b.toString(16).padStart(2, '0')).join('');
  }

  async function authHeader() {
    const origin = 'https://music.youtube.com';
    const ts = Math.floor(Date.now() / 1000);
    const parts = [];
    const pairs = [
      ['SAPISIDHASH', cookie('SAPISID') || cookie('__Secure-3PAPISID')],
      ['SAPISID1PHASH', cookie('__Secure-1PAPISID')],
      ['SAPISID3PHASH', cookie('__Secure-3PAPISID')],
    ];
    for (const [label, sid] of pairs) {
      if (!sid) continue;
      parts.push(`${label} ${ts}_${await sha1hex(`${ts} ${sid} ${origin}`)}`);
    }
    return parts.join(' ');
  }

  async function browse(body) {
    const key = ytcfg.get('INNERTUBE_API_KEY');
    const ctx = ytcfg.get('INNERTUBE_CONTEXT');
    const headers = {
      'Content-Type': 'application/json',
      'X-Origin': 'https://music.youtube.com',
      'X-Goog-AuthUser': String(ytcfg.get('SESSION_INDEX') || 0),
    };
    const auth = await authHeader();
    if (auth) headers['Authorization'] = auth;
    const visitor = ytcfg.get('VISITOR_DATA');
    if (visitor) headers['X-Goog-Visitor-Id'] = visitor;
    const res = await fetch(`/youtubei/v1/browse?key=${encodeURIComponent(key)}&prettyPrint=false`, {
      method: 'POST', credentials: 'include', headers,
      body: JSON.stringify(Object.assign({ context: ctx }, body)),
    });
    if (!res.ok) throw new Error('HTTP ' + res.status);
    return res.json();
  }

  const text = (t) => (t && t.runs ? t.runs.map(r => r.text).join('') : (t && t.simpleText) || '');

  function lastThumb(obj) {
    try {
      const th = obj.musicThumbnailRenderer.thumbnail.thumbnails;
      return th[th.length - 1].url || '';
    } catch (_) { return ''; }
  }

  function collect(node, out, tokens) {
    if (!node || typeof node !== 'object') return;
    if (Array.isArray(node)) { for (const n of node) collect(n, out, tokens); return; }

    const two = node.musicTwoRowItemRenderer;
    if (two) {
      const bid = two.navigationEndpoint && two.navigationEndpoint.browseEndpoint && two.navigationEndpoint.browseEndpoint.browseId;
      if (bid && bid.startsWith('VL')) {
        out.push({ id: bid.slice(2), title: text(two.title), subtitle: text(two.subtitle), thumb: lastThumb(two.thumbnailRenderer) });
      }
    }
    const row = node.musicResponsiveListItemRenderer;
    if (row) {
      const bid = row.navigationEndpoint && row.navigationEndpoint.browseEndpoint && row.navigationEndpoint.browseEndpoint.browseId;
      if (bid && bid.startsWith('VL')) {
        const cols = row.flexColumns || [];
        const col = (i) => cols[i] && cols[i].musicResponsiveListItemFlexColumnRenderer ? text(cols[i].musicResponsiveListItemFlexColumnRenderer.text) : '';
        out.push({ id: bid.slice(2), title: col(0), subtitle: col(1), thumb: lastThumb(row.thumbnail) });
      }
    }
    if (node.nextContinuationData && node.nextContinuationData.continuation) tokens.push(node.nextContinuationData.continuation);
    if (node.continuationCommand && node.continuationCommand.token) tokens.push(node.continuationCommand.token);

    for (const k in node) {
      if (k === 'musicTwoRowItemRenderer' || k === 'musicResponsiveListItemRenderer') continue;
      collect(node[k], out, tokens);
    }
  }

  async function getPlaylists() {
    try {
      if (!window.ytcfg) throw new Error('página ainda carregando');
      const out = [];
      let tokens = [];
      collect(await browse({ browseId: 'FEmusic_liked_playlists' }), out, tokens);
      for (let page = 0; page < 8 && tokens.length; page++) {
        const tok = tokens.shift();
        const next = [];
        collect(await browse({ continuation: tok }), out, next);
        tokens = next;
      }
      const seen = new Set();
      const items = out.filter(p => p.id && !seen.has(p.id) && seen.add(p.id));
      post({ type: 'playlists', items, error: '' });
    } catch (e) {
      post({ type: 'playlists', items: [], error: String(e && e.message || e) });
    }
  }

  function setVolume(v) {
    v = Math.max(0, Math.min(100, Math.round(v)));
    const p = player();
    if (p && typeof p.setVolume === 'function') {
      p.setVolume(v);
      if (typeof p.unMute === 'function' && v > 0) p.unMute();
    } else if (video()) {
      video().volume = v / 100;
    }
    // Mantém o slider do site em sincronia (e o volume salvo do YTM)
    const slider = $('ytmusic-player-bar #volume-slider');
    if (slider) {
      try { slider.value = v; slider.dispatchEvent(new CustomEvent('change', { bubbles: true })); } catch (_) {}
    }
    return v;
  }

  window.__dial = {
    state,
    toggle() {
      const p = player();
      if (p && typeof p.getPlayerState === 'function') {
        isPlaying() ? p.pauseVideo() : p.playVideo();
      } else if (!clickFirst(['ytmusic-player-bar #play-pause-button'])) {
        const v = video(); if (v) v.paused ? v.play() : v.pause();
      }
    },
    play() { const p = player(); if (p && p.playVideo) p.playVideo(); else { const v = video(); if (v) v.play(); } },
    pause() { const p = player(); if (p && p.pauseVideo) p.pauseVideo(); else { const v = video(); if (v) v.pause(); } },
    // em /watch?list= a primeira música já vem carregada: basta dar play.
    // Na página da playlist (/playlist?list=) aperta o "Tocar" do cabeçalho.
    startPage() {
      if (location.pathname !== '/playlist') { window.__dial.play(); return; }
      clickFirst([
        'ytmusic-responsive-header-renderer ytmusic-play-button-renderer',
        'ytmusic-detail-header-renderer ytmusic-play-button-renderer',
        '#header ytmusic-play-button-renderer',
        'ytmusic-responsive-header-renderer #action-buttons button',
      ]);
    },
    next() {
      if (!clickFirst(['ytmusic-player-bar .next-button', 'tp-yt-paper-icon-button.next-button'])) {
        const p = player(); if (p && p.nextVideo) p.nextVideo();
      }
    },
    prev() {
      if (!clickFirst(['ytmusic-player-bar .previous-button', 'tp-yt-paper-icon-button.previous-button'])) {
        const p = player(); if (p && p.previousVideo) p.previousVideo();
      }
    },
    volumeBy(delta) {
      const p = player();
      let cur = 50;
      try { if (p && p.getVolume) cur = p.getVolume(); else if (video()) cur = video().volume * 100; } catch (_) {}
      return setVolume(cur + delta);
    },
    shuffleQueue() {
      return clickFirst(['ytmusic-player-bar .shuffle', 'ytmusic-player-bar tp-yt-paper-icon-button.shuffle', 'tp-yt-paper-icon-button.shuffle']);
    },
    getPlaylists,
    // Aleatório ao escolher a playlist: liga o embaralhar e pula a 1ª música sem ela "vazar" no som.
    async shuffleStart() {
      const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
      const title = () => ((navigator.mediaSession && navigator.mediaSession.metadata) || {}).title || '';
      const v = video();
      if (v) v.muted = true;
      let ok = false;
      try {
        const before = title();
        ok = window.__dial.shuffleQueue();
        if (ok) {
          await sleep(400);
          window.__dial.next();
          for (let i = 0; i < 30 && title() === before; i++) await sleep(150);
        }
      } finally {
        await sleep(250);
        const v2 = video();
        if (v2) v2.muted = false;
      }
      return ok;
    },
  };

  // "Ainda está ouvindo?" — o YTM pausa depois de um tempo sem interação; confirma sozinho.
  function dismissYouThere() {
    const d = $('ytmusic-you-there-renderer');
    if (d && d.offsetParent !== null) {
      const b = d.querySelector('button, tp-yt-paper-button, yt-button-renderer');
      if (b) { b.click(); setTimeout(() => window.__dial.play(), 400); }
    }
  }

  setInterval(() => { dismissYouThere(); post(state()); }, 500);
  post({ type: 'ready' });
})();
