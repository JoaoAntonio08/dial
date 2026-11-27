// Dial — ponte dentro da página do Deezer.
// Usa o player do próprio site (window.dzPlayer); não baixa nada.
(() => {
  if (window.top !== window) return;
  if (!/(^|\.)deezer\.com$/.test(location.hostname)) return;
  if (window.__dial) return;

  window.addEventListener('beforeunload', (e) => { e.stopImmediatePropagation(); }, true);
  try {
    Object.defineProperty(window, 'onbeforeunload', { configurable: true, get: () => null, set: () => {} });
  } catch (_) {}

  const post = (msg) => { try { window.chrome.webview.postMessage(msg); } catch (_) {} };
  const $ = (s) => document.querySelector(s);
  const dz = () => window.dzPlayer;
  const call = (fn, def) => { try { const v = fn(); return v === undefined ? def : v; } catch (_) { return def; } };

  function clickFirst(selectors) {
    for (const s of selectors) {
      const el = $(s);
      if (el && !el.disabled) { el.click(); return true; }
    }
    return false;
  }

  // ---------- conta ----------
  const user = { id: 0, token: '', loved: '', checkedAt: 0, known: false };
  async function refreshUser(force) {
    if (!force && Date.now() - user.checkedAt < 30000) return user;
    user.checkedAt = Date.now();
    try {
      const r = await fetch('/ajax/gw-light.php?method=deezer.getUserData&input=3&api_version=1.0&api_token=', { credentials: 'include' });
      const j = await r.json();
      const res = j && j.results;
      user.id = Number(res && res.USER && res.USER.USER_ID) || 0;
      user.token = (res && res.checkForm) || '';
      user.loved = String((res && res.USER && res.USER.LOVEDTRACKS_ID) || '');
      user.known = !!res;
    } catch (_) {}
    return user;
  }

  async function gw(method, body) {
    await refreshUser(false);
    const url = `/ajax/gw-light.php?method=${method}&input=3&api_version=1.0&api_token=${encodeURIComponent(user.token)}`;
    const r = await fetch(url, { method: 'POST', credentials: 'include', body: JSON.stringify(body) });
    const j = await r.json();
    if (j && j.error && Object.keys(j.error).length) throw new Error(JSON.stringify(j.error).slice(0, 120));
    return j.results;
  }

  // ---------- estado ----------
  function cover(md5, type) {
    return md5 ? `https://e-cdns-images.dzcdn.net/images/${type || 'cover'}/${md5}/500x500-000000-80-0-0.jpg` : '';
  }

  function state() {
    const p = dz();
    const song = p ? call(() => p.getCurrentSong(), null) : null;
    const md = navigator.mediaSession ? navigator.mediaSession.metadata : null;
    const playing = p ? !!call(() => p.isPlaying(), false) : false;
    const has = !!(song && (song.SNG_TITLE || song.SNG_ID));
    let art = song ? cover(song.ALB_PICTURE) : '';
    if (!art && md && md.artwork && md.artwork.length) art = md.artwork[md.artwork.length - 1].src || '';
    const isAd = !!(song && (song.__TYPE__ === 'ad' || song.TYPE === 'ad'));
    return {
      type: 'state',
      title: (song && song.SNG_TITLE) || (md && md.title) || '',
      artist: (song && song.ART_NAME) || (md && md.artist) || '',
      album: (song && song.ALB_TITLE) || (md && md.album) || '',
      art,
      playing,
      time: p ? Number(call(() => p.getPosition(), 0)) || 0 : 0,
      duration: p ? Number(call(() => p.getDuration(), 0)) || Number(song && song.DURATION) || 0 : 0,
      volume: p ? Math.round((Number(call(() => p.getVolume(), 0.5)) || 0) * 100) : -1,
      loggedIn: user.id > 0,
      // página montada e conta já conferida (sem isso o aviso de login apareceria antes da hora)
      hasPlayer: !!p && user.known,
      ps: playing ? 1 : has ? 2 : -1,
      ad: isAd,
    };
  }

  // ---------- playlists ----------
  async function getPlaylists() {
    try {
      await refreshUser(true);
      if (!user.id) { post({ type: 'playlists', items: [], error: 'entre na sua conta do Deezer' }); return; }
      const res = await gw('deezer.pageProfile', { USER_ID: String(user.id), tab: 'playlists', nb: 200 });
      const data = (res && res.TAB && res.TAB.playlists && res.TAB.playlists.data) || [];
      const items = [];
      if (user.loved) items.push({ id: user.loved, title: 'Músicas favoritas', subtitle: 'Automática', thumb: '' });
      for (const pl of data) {
        const id = String(pl.PLAYLIST_ID || '');
        if (!id || id === user.loved) continue;
        const n = pl.NB_SONG ? `${pl.NB_SONG} músicas` : '';
        items.push({
          id,
          title: pl.TITLE || 'Playlist',
          subtitle: [pl.PARENT_USERNAME && String(pl.PARENT_USER_ID) !== String(user.id) ? pl.PARENT_USERNAME : '', n].filter(Boolean).join(' · '),
          thumb: pl.PLAYLIST_PICTURE ? `https://e-cdns-images.dzcdn.net/images/${pl.PICTURE_TYPE || 'playlist'}/${pl.PLAYLIST_PICTURE}/250x250-000000-80-0-0.jpg` : '',
        });
      }
      post({ type: 'playlists', items, error: '' });
    } catch (e) {
      post({ type: 'playlists', items: [], error: String(e && e.message || e) });
    }
  }

  function volumeTo(v) {
    v = Math.max(0, Math.min(100, Math.round(v)));
    try { dz().control.setVolume(v / 100); } catch (_) {}
    return v;
  }

  window.__dial = {
    state,
    toggle() {
      try { dz().control.togglePause(); return; } catch (_) {}
      clickFirst(['[data-testid="play_button_pause"]', '[data-testid="play_button_play"]']);
    },
    play() { try { dz().control.play(); } catch (_) { clickFirst(['[data-testid="play_button_play"]']); } },
    pause() { try { dz().control.pause(); } catch (_) { clickFirst(['[data-testid="play_button_pause"]']); } },
    next() { try { dz().control.nextSong(); } catch (_) { clickFirst(['[data-testid="next_track_button"]']); } },
    prev() { try { dz().control.prevSong(); } catch (_) { clickFirst(['[data-testid="previous_track_button"]']); } },
    volumeBy(delta) {
      const p = dz();
      const cur = p ? Math.round((Number(call(() => p.getVolume(), 0.5)) || 0) * 100) : 50;
      return volumeTo(cur + delta);
    },
    // a página da playlist abriu: aperta o "Ouvir" dela
    startPage() {
      if (!clickFirst([
        '[data-testid="playlist-play_small-button"]',
        '[data-testid="play-button"]',
        'button[aria-label="Ouvir"]',
        'button[aria-label="Listen"]',
      ])) window.__dial.play();
    },
    async shuffleStart() {
      try { dz().control.setShuffle(true); } catch (_) { return false; }
      await new Promise((r) => setTimeout(r, 300));
      window.__dial.next();
      return true;
    },
    getPlaylists,
  };

  refreshUser(true);
  setInterval(() => { refreshUser(false); post(state()); }, 500);
  post({ type: 'ready' });
})();
