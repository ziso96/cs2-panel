/*
 * CS2 Panel: a fake server for the browser demo.
 * It imitates the endpoints CS2Panel.exe serves (fetch and EventSource) in the browser
 * and sends GSI data for a short match on de_mirage.
 */
(function () {
  "use strict";
  const DEMO = window.CS2_DEMO || { equipment: [], agents: [], sounds: [] };
  const json = (data) => new Response(JSON.stringify(data), { headers: { "Content-Type": "application/json" } });
  let records = { version: 1, modes: {}, totals: { kills: 0, hs: 0, aces: 0, matches: 0 } };

  const realFetch = window.fetch.bind(window);
  window.fetch = function (input, init) {
    const url = typeof input === "string" ? input : input.url;
    const path = url.split("?")[0];
    switch (path) {
      case "/config": return Promise.resolve(json({ lang: "english", conlog: false }));
      case "/records":
        if (init && init.method === "POST") {
          try { records = JSON.parse(init.body); } catch (e) { /* ignore */ }
          return Promise.resolve(json({ ok: true }));
        }
        return Promise.resolve(json(records));
      case "/sounds-list": return Promise.resolve(json(DEMO.sounds));
      case "/equipment-list": return Promise.resolve(json(DEMO.equipment));
      case "/agents-list": return Promise.resolve(json(DEMO.agents));
      case "/dump": return Promise.resolve(json({ ok: true }));
      // The demo has no screenshots: an empty response = "no image captured"
      case "/roundshot": return Promise.resolve(new Response(null, { status: 204 }));
      case "/ocr": return Promise.resolve(json([]));
    }
    return realFetch(input, init);
  };

  // ---------- saxta EventSource('/events') ----------
  const STEAM = "76561190000000001";
  const WEAPONS = [
    { name: "weapon_ak47", type: "Rifle", clip: 30 },
    { name: "weapon_glock", type: "Pistol", clip: 20 },
    { name: "weapon_knife_t", type: "Knife", clip: 0 },
  ];
  const game = { round: 0, phase: "freezetime", tick: 0, kills: 0, deaths: 0, assists: 0, mvps: 0,
    roundKills: 0, roundHs: 0, hp: 100, armor: 100, money: 2400, ammo: 30, ct: 0, t: 0 };

  function snapshot() {
    const alive = game.hp > 0;
    const weapons = {};
    WEAPONS.forEach((w, i) => {
      weapons["weapon_" + i] = Object.assign(
        { name: w.name, paintkit: "default", type: w.type, state: i === 0 ? "active" : "holstered" },
        w.clip ? { ammo_clip: i === 0 ? game.ammo : w.clip, ammo_clip_max: w.clip, ammo_reserve: 90 } : {},
      );
    });
    return {
      provider: { name: "Counter-Strike: Global Offensive", appid: 730, version: 14000, steamid: STEAM, timestamp: Math.floor(Date.now() / 1000) },
      map: { mode: "competitive", name: "de_mirage", phase: game.round >= 12 ? "gameover" : "live", round: game.round,
        team_ct: { score: game.ct }, team_t: { score: game.t }, num_matches_to_win_series: 0 },
      round: { phase: game.phase, win_team: game.phase === "over" ? (game.lastWin || "T") : undefined },
      player: {
        steamid: STEAM, name: "Demo Player", team: "T", activity: "playing",
        state: { health: game.hp, armor: alive ? game.armor : 0, helmet: alive, flashed: 0, smoked: 0, burning: 0,
          money: game.money, round_kills: game.roundKills, round_killhs: game.roundHs, equip_value: alive ? 4100 : 0 },
        match_stats: { kills: game.kills, assists: game.assists, deaths: game.deaths, mvps: game.mvps, score: game.kills * 2 + game.assists },
        weapons: alive ? weapons : {},
      },
    };
  }

  function step() {
    game.tick++;
    const t = game.tick % 20; // one round ≈ 20 seconds
    if (t === 1) {
      game.round++; game.phase = "freezetime"; game.hp = 100; game.armor = 100; game.ammo = 30;
      game.roundKills = 0; game.roundHs = 0; game.money = Math.min(16000, game.money + 1900);
    } else if (t === 3) {
      game.phase = "live";
    } else if (game.phase === "live" && [6, 9, 12].includes(t) && game.hp > 0) {
      game.kills++; game.roundKills++; game.ammo = Math.max(3, game.ammo - 7);
      if (t !== 9) { game.roundHs++; }
      game.money += 300;
    } else if (game.phase === "live" && t === 14 && game.round % 3 === 0 && game.hp > 0) {
      game.hp = 0; game.deaths++;
    } else if (game.phase === "live" && t > 4 && game.hp > 30) {
      game.hp -= 3;
    } else if (t === 16) {
      game.phase = "over";
      const win = game.hp > 0;
      game.lastWin = win ? "T" : "CT";
      if (win) { game.t++; if (game.roundKills >= 3) game.mvps++; } else { game.ct++; }
    }
    // After 12 rounds the match ends and the demo STOPS (it used to loop forever).
    if (game.round >= 12 && t === 16) game.finished = true;
    return snapshot();
  }
  function resetGame() {
    Object.assign(game, { round: 0, phase: "freezetime", tick: 0, kills: 0, deaths: 0, assists: 0, mvps: 0,
      roundKills: 0, roundHs: 0, hp: 100, armor: 100, money: 2400, ammo: 30, ct: 0, t: 0, finished: false });
  }

  // ---------- Sound: the demo starts MUTED and plays sound only after the user presses "Sound on" ----------
  // The panel plays sounds with Web Audio (AudioContext) and speech (speechSynthesis).
  // Every AudioContext's output goes through a "mute" GainNode, so sound can be turned off without changing the panel's code.
  let soundOn = false;
  const contexts = [];
  const RealAudioContext = window.AudioContext || window.webkitAudioContext;
  if (RealAudioContext) {
    class DemoAudioContext extends RealAudioContext {
      constructor(options) {
        super(options);
        this._mute = this.createGain();
        this._mute.gain.value = soundOn && !document.hidden ? 1 : 0;
        this._mute.connect(super.destination);
        contexts.push(this);
      }
      get destination() { return this._mute || super.destination; }
    }
    window.AudioContext = DemoAudioContext;
    window.webkitAudioContext = DemoAudioContext;
  }
  const synth = window.speechSynthesis;
  if (synth) {
    const realSpeak = synth.speak.bind(synth);
    synth.speak = (u) => { if (soundOn && !document.hidden) realSpeak(u); };
  }
  function applySound() {
    const audible = soundOn && !document.hidden;
    contexts.forEach((c) => { c._mute.gain.value = audible ? 1 : 0; });
    if (!audible && synth) synth.cancel();
    const btn = document.getElementById("demoSound");
    if (btn) btn.textContent = soundOn ? "🔊 Sound: on" : "🔇 Sound: off";
  }
  // When the tab goes to the background (another tab, minimised window), both sound and match pause.
  document.addEventListener("visibilitychange", applySound);

  function wireBanner() {
    const btn = document.getElementById("demoSound");
    const restart = document.getElementById("demoRestart");
    btn?.addEventListener("click", () => { soundOn = !soundOn; applySound(); });
    restart?.addEventListener("click", () => { resetGame(); });
    applySound();
  }
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", wireBanner);
  else wireBanner();

  class DemoEventSource extends EventTarget {
    constructor(url) {
      super();
      this.url = url;
      this.readyState = 1;
      this.onmessage = null;
      this.onerror = null;
      // No new data is sent while the tab is hidden or after the match ends.
      this._timer = setInterval(() => {
        if (document.hidden || game.finished) return;
        this._emit("gsi", step());
        const restart = document.getElementById("demoRestart");
        if (restart) restart.hidden = !game.finished;
      }, 1000);
      setTimeout(() => this._emit("gsi", step()), 200);
    }
    _emit(type, data) {
      this.dispatchEvent(new MessageEvent(type, { data: JSON.stringify(data) }));
    }
    close() { clearInterval(this._timer); this.readyState = 2; }
  }
  const RealEventSource = window.EventSource;
  window.EventSource = function (url, opts) {
    return url === "/events" ? new DemoEventSource(url) : new RealEventSource(url, opts);
  };
})();
