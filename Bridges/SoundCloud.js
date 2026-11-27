// Dial — ponte dentro da página do SoundCloud.
// Lê e aperta os controles do próprio site; não baixa nada.
(() => {
  if (window.top !== window) return;
  if (!/(^|\.)soundcloud\.com$/.test(location.hostname)) return;
  if (window.__dial) return;

  window.addEventListener('beforeunload', (e) => { e.stopImmediatePropagation(); }, true);
  try {
    Object.defineProperty(window, 'onbeforeunload', { configurable: true, get: () => null, set: () => {} });
  } catch (_) {}

  const post = (msg) => { try { window.chrome.webview.postMessage(msg); } catch (_) {} };
  const $ = (s) => document.querySelector(s);

  // O SoundCloud toca por um <audio> que não fica na página: guarda o último que deu play.
  let media = null;
  const origPlay = HTMLMediaElement.prototype.play;
  HTMLMediaElement.prototype.play = function () { media = this; return origPlay.apply(this, arguments); };

  // client_id público que o próprio site usa nas chamadas à api-v2
  let clientId = '';
  const sniff = (url) => {
    try {
      const m = String(url).match(/[?&]client_id=([A-Za-z0-9]+)/);
      if (m && String(url).includes('api-v2.soundcloud.com')) clientId = m[1];
    } catch (_) {}
  };
  const origFetch = window.fetch;
  window.fetch = function (input) { sniff(typeof input === 'string' ? input : input && input.url); return origFetch.apply(this, arguments); };
  const origOpen = XMLHttpRequest.prototype.open;
  XMLHttpRequest.prototype.open = function (method, url) { sniff(url); return origOpen.apply(this, arguments); };

  function clickFirst(selectors) {
    for (const s of selectors) {
      const el = $(s);
      if (el && !el.disabled) { el.click(); return true; }
    }
    return false;
  }

  function clock(text) {
    const parts = String(text || '').trim().split(':').map((n) => parseInt(n, 10));
    if (!parts.length || parts.some(isNaN)) return 0;
    return parts.reduce((acc, n) => acc * 60 + n, 0);
  }

  function cookie(name) {
    const m = document.cookie.match(new RegExp('(?:^|;\\s*)' + name + '=([^;]+)'));
    return m ? decodeURIComponent(m[1]) : '';
  }

  const isPlaying = () => !!$('.playControls__play.playing');
  const loggedIn = () => !!$('.header__userNavUsernameButton') || (!!cookie('oauth_token') && !$('.header__loginMenu'));

  function art() {
    const el = $('.playbackSoundBadge span.sc-artwork');
    const bg = el ? getComputedStyle(el).backgroundImage || '' : '';
    const m = bg.match(/url\(["']?(.*?)["']?\)/);
    if (m) return m[1].replace(/-t\d+x\d+\./, '-t500x500.');
    const md = navigator.mediaSession && navigator.mediaSession.metadata;
    return md && md.artwork && md.artwork.length ? md.artwork[md.artwork.length - 1].src : '';
  }

  function volumeNow() {
    const w = $('.volume__sliderWrapper');
    const v = w ? parseFloat(w.getAttribute('aria-valuenow')) : NaN;
    if (!isNaN(v)) return Math.round(v * 100);
    return media ? Math.round(media.volume * 100) : -1;
  }

  function state() {
    const t = $('.playbackSoundBadge__titleLink');
    const a = $('.playbackSoundBadge__lightLink');
    const md = navigator.mediaSession ? navigator.mediaSession.metadata : null;
    const playing = isPlaying();
    const has = !!t;
    const passed = $('.playbackTimeline__timePassed span[aria-hidden]');
    const total = $('.playbackTimeline__duration span[aria-hidden]');
    const time = media && !isNaN(media.currentTime) ? media.currentTime : clock(passed && passed.textContent);
    const dur = media && isFinite(media.duration) && media.duration > 0 ? media.duration : clock(total && total.textContent);
    return {
      type: 'state',
      title: (t && (t.getAttribute('title') || t.textContent.trim())) || (md && md.title) || '',
      artist: (a && (a.getAttribute('title') || a.textContent.trim())) || (md && md.artist) || '',
      album: '',
      art: has ? art() : '',
      playing,
      time,
      duration: dur,
      volume: volumeNow(),
      loggedIn: loggedIn(),
      // cabeçalho montado: dá para saber se a conta está conectada
      hasPlayer: !!($('.header__userNavUsernameButton') || $('.header__loginMenu')),
      ps: playing ? 1 : has ? 2 : -1,
      ad: !!$('.playbackSoundBadge .sc-label-promoted, .playControls__ad'),
    };
  }

  // ---------- playlists ----------
  async function getPlaylists() {
    try {
      const token = cookie('oauth_token');
      if (!token) { post({ type: 'playlists', items: [], error: 'entre na sua conta do SoundCloud' }); return; }
      for (let i = 0; i < 20 && !clientId; i++) await new Promise((r) => setTimeout(r, 250));
      if (!clientId) throw new Error('o site ainda não terminou de carregar');
      const items = [{ id: '/you/likes', title: 'Curtidas', subtitle: 'Automática', thumb: '' }];
      const seen = new Set(['/you/likes']);
      let url = `https://api-v2.soundcloud.com/me/library/all?client_id=${clientId}&limit=100&offset=0&linked_partitioning=1`;
      for (let page = 0; url && page < 5; page++) {
        const r = await origFetch(url, { headers: { Authorization: 'OAuth ' + token } });
        if (!r.ok) throw new Error('SoundCloud respondeu ' + r.status);
        const j = await r.json();
        for (const it of j.collection || []) {
          const pl = it.playlist || it.system_playlist;
          if (!pl || !pl.permalink_url) continue;
          let path = '';
          try { path = new URL(pl.permalink_url).pathname; } catch (_) { continue; }
          if (seen.has(path)) continue;
          seen.add(path);
          const n = pl.track_count ? `${pl.track_count} faixas` : '';
          const owner = pl.user && pl.user.username ? pl.user.username : '';
          items.push({
            id: path,
            title: pl.title || 'Playlist',
            subtitle: [owner, n].filter(Boolean).join(' · '),
            thumb: (pl.artwork_url || pl.calculated_artwork_url || '').replace('-large.', '-t300x300.'),
          });
        }
        url = j.next_href ? `${j.next_href}${j.next_href.includes('client_id=') ? '' : '&client_id=' + clientId}` : '';
      }
      post({ type: 'playlists', items, error: '' });
    } catch (e) {
      post({ type: 'playlists', items: [], error: String(e && e.message || e) });
    }
  }

  // atalho do próprio site: Shift + seta para cima/baixo mexe o volume
  function volumeKey(up) {
    const opts = { key: up ? 'ArrowUp' : 'ArrowDown', code: up ? 'ArrowUp' : 'ArrowDown', keyCode: up ? 38 : 40, which: up ? 38 : 40, shiftKey: true, bubbles: true };
    document.body.dispatchEvent(new KeyboardEvent('keydown', opts));
    document.body.dispatchEvent(new KeyboardEvent('keyup', opts));
  }

  window.__dial = {
    state,
    toggle() { clickFirst(['.playControls__play']); },
    play() { if (!isPlaying()) clickFirst(['.playControls__play']); },
    pause() { if (isPlaying()) clickFirst(['.playControls__play']); },
    next() { clickFirst(['.playControls__next']); },
    prev() { clickFirst(['.playControls__prev']); },
    volumeBy(delta) {
      const cur = volumeNow();
      const steps = Math.max(1, Math.round(Math.abs(delta) / 10));
      for (let i = 0; i < steps; i++) volumeKey(delta > 0);
      return cur < 0 ? -1 : Math.max(0, Math.min(100, cur + delta));
    },
    // a página da playlist (ou das curtidas) abriu: aperta o play dela
    startPage() {
      clickFirst([
        '.fullHero__playButton .sc-button-play',
        '.listenHero .sc-button-play',
        '.sc-button-play.sc-button-xxlarge',
        '.soundList__item .sc-button-play',
        '.lazyLoadingList__list .sc-button-play',
      ]);
    },
    async shuffleStart() {
      const s = $('.shuffleControl');
      if (!s) return false;
      if (!s.classList.contains('m-shuffling')) s.click();
      await new Promise((r) => setTimeout(r, 300));
      window.__dial.next();
      return true;
    },
    getPlaylists,
  };

  const start = () => {
    setInterval(() => post(state()), 500);
    post({ type: 'ready' });
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
  else start();
})();
