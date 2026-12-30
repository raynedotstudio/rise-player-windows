// Plays Spotify through the small player that Spotify makes for other sites to embed (open.spotify.com/embed), which
// takes far less memory than its web app. Spotify's player streams and decrypts the audio through the browser's
// licensed DRM module, exactly as it does on any site with one; the app only sends commands and listens for state.
//
// It runs on a small text file of open.spotify.com. Each song has a player of its own in a frame, told what to do with
// the messages of Spotify's iFrame API. The frame of the next song is opened while this one plays, so that it starts at
// once. Should Spotify change this player, the app opens the web app instead (see bridge.js).
(() => {
    'use strict';
    const LightPath = '/robots.txt';
    const EmbedPath = '/embed/track/';

    if (window.top !== window || location.pathname !== LightPath || window.__riseSpotify) return;

    // Windows' web view, or the message handler of WebKit's on macOS and Linux.
    const app = window.chrome && window.chrome.webview ? window.chrome.webview : window.webkit.messageHandlers.rise;
    const post = (message) => app.postMessage(message);
    const note = (message) => post({ type: 'note', message });
    const finite = (value) => (Number.isFinite(value) ? value : 0);
    const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
    const describe = (error) => {
        const text = error && (error.message || error.name);
        return text ? String(text) : 'Spotify could not play this track.';
    };
    const until = async (isDone, timeoutMs) => {
        const end = performance.now() + timeoutMs;
        while (!isDone()) {
            if (performance.now() >= end) return false;
            await delay(20);
        }
        return true;
    };

    // How long a frame has to load and make its player known to Spotify, and then to be heard.
    const OpenMs = 8000;
    const StartMs = 4500;
    // A frame that has done nothing by then is told again.
    const AgainMs = 1500;
    // The next song's frame is opened once this one has settled, so that skipping through songs does not open two each.
    const SettleMs = 4000;
    // A frame's sign-in lasts 50 minutes, so one that has waited for longer than this is opened again.
    const FreshMs = 40 * 60 * 1000;
    // A song that should be heard, but has stood still for this long, is started again where it was.
    const StuckMs = 6000;
    // The connection behind a song that was paused for longer than this may be gone.
    const LongPauseMs = 15 * 60 * 1000;
    const RestartWaits = [0, 2000, 6000, 15000];

    // ---- The sign-in ------------------------------------------------------------------------------------------------------

    // The sign-in is that of the browser profile. Spotify puts a new token into every player it serves, and the app's
    // other requests use it too.
    const RenewBeforeMs = 10 * 60 * 1000;
    const LastTrackKey = 'rise-last-track';
    // Any track will do to be served a player, until there is one the listener has played.
    const AnyTrack = '7qiZfU4dY1lWllzX7mPBI3';
    const lastTrack = () => localStorage.getItem(LastTrackKey) || AnyTrack;

    class SignedOut extends Error { }
    // The song is why it does not play, so there is no use in trying again.
    class Refused extends Error { }

    let expiresAtMs = 0;
    const noteSession = (session, isAsked = false) => {
        if (!session || !session.accessToken || session.isAnonymous) throw new SignedOut('Spotify needs you to sign in again.');
        const expiry = finite(session.accessTokenExpirationTimestampMs);
        // Saved now and then, not for every song.
        if (!isAsked && expiry < expiresAtMs + RenewBeforeMs) return;
        expiresAtMs = expiry;
        post({ type: 'token', accessToken: session.accessToken, clientToken: '', expiresAtMs: expiry });
    };

    const readPage = (page) => {
        const data = page.getElementById('__NEXT_DATA__');
        const { state, status } = data ? JSON.parse(data.textContent).props.pageProps : {};
        if (status === 404) throw new Refused('Spotify does not have this track.');
        if (!state) throw new Error('Spotify served no player.');
        return { session: state.settings.session, track: state.data && state.data.entity };
    };

    const renewSession = async () => {
        const response = await fetch(EmbedPath + lastTrack(), { cache: 'no-store', signal: AbortSignal.timeout(OpenMs) });
        const page = new DOMParser().parseFromString(await response.text(), 'text/html');
        try {
            const { session } = readPage(page);
            noteSession(session, true);
            return session.accessToken;
        } catch (error) {
            // The track that was played last is gone from Spotify.
            if (!(error instanceof Refused) || !localStorage.getItem(LastTrackKey)) throw error;
            localStorage.removeItem(LastTrackKey);
            return await renewSession();
        }
    };

    // Full tracks need Premium, and the browser's DRM module: Widevine, or FairPlay in WebKit.
    const checkAccount = async (token) => {
        const isWebKit = !(window.chrome && window.chrome.webview);
        const configurations = [{
            initDataTypes: [isWebKit ? 'sinf' : 'cenc'],
            audioCapabilities: [{ contentType: 'audio/mp4; codecs="mp4a.40.2"' }],
        }];
        try {
            await navigator.requestMediaKeySystemAccess(isWebKit ? 'com.apple.fps' : 'com.widevine.alpha', configurations);
        } catch {
            post({ type: 'unavailable', message: "This computer's web runtime can't play Spotify's protected audio.", premiumRequired: false });
            return;
        }
        try {
            const response = await fetch('https://spclient.wg.spotify.com/melody/v1/product_state', {
                headers: { Authorization: `Bearer ${token}`, Accept: 'application/json' },
                signal: AbortSignal.timeout(OpenMs),
            });
            const product = response.ok ? (await response.json()).catalogue : '';
            if (product && product !== 'premium') {
                post({ type: 'unavailable', message: 'Spotify Premium is needed to play full songs.', premiumRequired: true });
            }
        } catch {
            // Not known; a song tells.
        }
    };

    // ---- A song's frame -----------------------------------------------------------------------------------------------------

    // The song being heard, the one being started, and the one that waits for its turn.
    let active = null;
    let opening = null;
    let standby = null;
    // The song before this one, whose frame stays until the next is heard.
    let finished = null;

    const players = new Set();
    const isHeard = (player) => player === active || player === opening;

    const volumeProperty = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'volume');
    let share = 1;
    const applyVolume = (player) => {
        if (player.media) volumeProperty.set.call(player.media, isHeard(player) && !player.isSilent ? Math.min(1, Math.max(0, share)) : 0);
    };

    // Listens to what a frame's player does. The frame's window is that of the empty page it starts with, or a new one,
    // so this is done for both, before Spotify's scripts run.
    const watch = (player) => {
        const frame = player.element.contentWindow;
        if (!frame || frame.__riseWatched) return;
        frame.__riseWatched = true;
        // Nobody sees the frame; it should never pause itself for that.
        Object.defineProperty(frame.Document.prototype, 'hidden', { configurable: true, get: () => false });
        Object.defineProperty(frame.Document.prototype, 'visibilityState', { configurable: true, get: () => 'visible' });

        const originalFetch = frame.fetch;
        frame.fetch = function (input, init) {
            const result = originalFetch.apply(this, arguments);
            try {
                const url = typeof input === 'string' ? input : (input && input.url) || String(input);
                // Before this, the player ignores what it is told.
                if (url.includes('/track-playback/v1/devices') && init && init.method === 'POST') {
                    result.then((response) => { if (response.ok) player.isRegistered = true; }).catch(() => { });
                }
            } catch {
                // Never get in the page's way.
            }
            return result;
        };

        const adopt = (media) => {
            player.media = media;
            if (media.__riseWatched) return;
            media.__riseWatched = true;
            // The player's own slider has no say.
            Object.defineProperty(media, 'volume', {
                configurable: true,
                get: () => volumeProperty.get.call(media),
                set: () => applyVolume(player),
            });
            applyVolume(player);
            for (const event of ['playing', 'pause', 'ended', 'seeked', 'waiting']) {
                media.addEventListener(event, () => { if (player.media === media) onMedia(player, event); });
            }
            media.addEventListener('timeupdate', () => { if (player === active) sound.update(); });
        };
        const prototype = frame.HTMLMediaElement.prototype;
        const originalPlay = prototype.play;
        prototype.play = function () {
            try { adopt(this); } catch { }
            return originalPlay.apply(this, arguments);
        };
    };

    // What Spotify's player says.
    window.addEventListener('message', (event) => {
        const { type, payload } = event.data || {};
        if (type !== 'error') return;
        const player = [...players].find((candidate) => candidate.element.contentWindow === event.source);
        if (!player) return;
        player.problem = (payload && payload.message) || 'Spotify could not play this track.';
        note(`Spotify's player says: ${player.problem}`);
    });

    class Superseded extends Error {
        constructor() { super('Another track was requested.'); }
    }

    const open = (trackId) => {
        const element = document.createElement('iframe');
        element.allow = 'autoplay; encrypted-media';
        // Not drawn: the player would move its bars many times a second, for nobody to see.
        element.style.display = 'none';
        element.src = EmbedPath + trackId;
        const player = {
            trackId, element, openedAt: performance.now(), track: null, media: null,
            isRegistered: false, isPlaying: false, isSilent: false, isStale: false, problem: '', pausedAt: 0, seekTarget: -1,
        };
        players.add(player);
        document.body.append(element);
        const watching = setInterval(() => {
            try { watch(player); } catch { /* Not a page of Spotify's, as without a connection. */ }
            const page = element.contentDocument;
            if (!players.has(player) || (page && page.URL.includes(EmbedPath) && page.readyState === 'complete')) clearInterval(watching);
        }, 1);
        watch(player);
        return player;
    };

    const close = (player) => {
        if (!player || !players.delete(player)) return;
        if (standby === player) standby = null;
        player.element.remove();
    };

    const tell = (player, command, details) => {
        const frame = player.element.contentWindow;
        if (frame) frame.postMessage({ command, ...details }, location.origin);
    };

    // Reads the track's details once the frame has them. False while it does not.
    const readTrack = (player) => {
        if (player.track) return true;
        const page = player.element.contentDocument;
        if (!page || !page.getElementById('__NEXT_DATA__') || page.readyState === 'loading') return false;
        const { session, track } = readPage(page);
        noteSession(session);
        if (!track) throw new Refused('Spotify does not have this track.');
        if (track.isPlayable === false) throw new Refused('Spotify does not have this track in your country.');
        player.track = track;
        return true;
    };

    // Starts the track from its beginning. Ends once it is heard.
    const start = async (player, isWanted) => {
        const wait = async (isDone, timeoutMs) => {
            const isOver = await until(() => !isWanted() || isDone(), timeoutMs);
            if (!isWanted()) throw new Superseded();
            return isOver;
        };
        if (!await wait(() => readTrack(player) && player.isRegistered, OpenMs)) {
            throw new Error("Spotify's player took too long to open.");
        }
        player.isPlaying = false;
        player.problem = '';
        const isOver = () => player.isPlaying || player.problem;
        tell(player, 'play');
        if (!await wait(isOver, AgainMs) && !player.media) tell(player, 'play');
        if (!await wait(isOver, StartMs) || !player.isPlaying) {
            throw new Error(player.problem || 'Spotify took too long to start this track.');
        }
    };

    // ---- What is playing -----------------------------------------------------------------------------------------------------

    const positionMs = (player) => (player.seekTarget >= 0 ? player.seekTarget : finite(player.media && player.media.currentTime) * 1000);
    const durationMs = (player) => {
        const heard = player.media && player.media.duration;
        return Number.isFinite(heard) && heard > 0 ? heard * 1000 : finite(player.track && player.track.duration);
    };

    // Whether the listener wants the song to be playing.
    let wantsSound = false;
    let movedAt = 0;
    let lastPosition = -1;
    let isStalled = false;
    let isRestarting = false;
    let nextId = '';
    let timer = 0;

    const sound = createSound({
        setVolume(value) {
            share = value;
            players.forEach(applyVolume);
        },
        isPlaying: () => !!active && active.isPlaying,
        position: () => (active ? positionMs(active) / 1000 : 0),
        duration: () => (active ? durationMs(active) / 1000 : 0),
        preview: async (item) => (item.track && item.track.audioPreview && item.track.audioPreview.url) || '',
    });
    const soundItem = (player) => ({ id: player.trackId, track: player.track });

    const postState = () => {
        if (!active || isRestarting) return;
        post({ type: 'state', playing: active.isPlaying && wantsSound, positionMs: positionMs(active), durationMs: durationMs(active) });
    };

    // Spotify moves to whole seconds; the rest is made up here, where the sound is loaded already.
    const finishSeek = (player) => {
        const target = player.seekTarget;
        player.seekTarget = -1;
        const missing = target / 1000 - player.media.currentTime;
        if (target >= 0 && missing > 0.02 && missing < 1) player.media.currentTime += missing;
    };

    const onMedia = (player, event) => {
        if (event === 'playing') player.isPlaying = true;
        if (event === 'pause' || event === 'ended') player.isPlaying = false;
        if (event === 'seeked') finishSeek(player);
        if (player !== active || isRestarting) return;
        movedAt = performance.now();
        if (event === 'ended') {
            active = null;
            stopTimer();
            // Kept until the next song is there: the browser may shut its DRM module down without any.
            finished = player;
            post({ type: 'ended' });
            return;
        }
        // Another of the listener's devices has taken over; Spotify plays on one at a time.
        if (event === 'pause' && wantsSound && !player.problem && durationMs(player) - positionMs(player) > 1000) {
            note("Spotify paused the track by itself, as when another device starts playing.");
            wantsSound = false;
        }
        if (event === 'pause') player.pausedAt = performance.now();
        if (event === 'playing') {
            wantsSound = true;
            player.problem = '';
        }
        if (event !== 'waiting') postState();
    };
    const stopTimer = () => {
        clearInterval(timer);
        timer = 0;
    };

    const openNext = () => {
        if (!nextId || !active || opening) return;
        if (standby && standby.trackId === nextId && isFresh(standby)) return;
        close(standby);
        standby = open(nextId);
    };
    const isFresh = (player) => !player.isStale && !player.problem && performance.now() - player.openedAt < FreshMs;

    // Once a second while a song is open.
    const check = () => {
        const player = active;
        if (!player || isRestarting) return;
        const position = positionMs(player);
        const now = performance.now();
        if (Math.abs(position - lastPosition) > 100 || !wantsSound) {
            movedAt = now;
            isStalled = false;
        }
        lastPosition = position;
        if (now - player.startedAt > SettleMs) {
            openNext();
            if (standby && !standby.isMeasured) measureNext(standby);
        }
        if (now - movedAt > 1500) {
            // The app's clock would run on otherwise.
            if (!isStalled) post({ type: 'stalled', positionMs: position });
            isStalled = true;
            if (player.problem || now - movedAt > StuckMs) restart(player);
            return;
        }
        postState();
    };

    const measureNext = (player) => {
        try {
            if (!readTrack(player)) return;
            player.isMeasured = true;
            sound.measure(soundItem(player));
        } catch {
            // Said again when it is played.
            player.isMeasured = true;
        }
    };

    // Starting a song and opening the frame of the next leave megabytes behind that the browser is in no hurry to collect.
    const TidyAfterMs = SettleMs + 6000;
    let tidyTimer = 0;
    const tidyLater = () => {
        if (typeof window.gc !== 'function') return;
        clearTimeout(tidyTimer);
        tidyTimer = setTimeout(() => window.gc({ type: 'major', execution: 'async' }), TidyAfterMs);
    };

    const takeOver = (player) => {
        const old = active || finished;
        active = player;
        opening = finished = null;
        if (old !== player) close(old);
        player.startedAt = movedAt = performance.now();
        lastPosition = -1;
        isStalled = false;
        stopTimer();
        timer = setInterval(check, 1000);
        tidyLater();
        localStorage.setItem(LastTrackKey, player.trackId);
    };

    const seekIn = (player, ms) => {
        const target = Math.max(0, Math.round(ms));
        player.seekTarget = target;
        tell(player, 'seek', { timestamp: Math.floor(target / 1000) });
    };

    const seekAndWait = async (player, ms) => {
        seekIn(player, ms);
        await until(() => player.seekTarget < 0, StartMs);
        player.seekTarget = -1;
    };

    // Silent at once, also when the player takes a moment to do as it is told.
    const hush = (player) => {
        if (!player) return;
        if (player.media) volumeProperty.set.call(player.media, 0);
        tell(player, 'pause');
    };

    // Starts a song that stood still again, in a new frame. It waits for the connection to be back first.
    const restart = async (player) => {
        isRestarting = true;
        const isWanted = () => active === player && wantsSound && isRestarting;
        note(`Starting the Spotify track again at ${Math.round(positionMs(player) / 1000)} s.`);
        hush(player);
        let failure = null;
        try {
            for (const wait of RestartWaits) {
                await until(() => !isWanted(), wait);
                await until(() => navigator.onLine || !isWanted(), 60000);
                if (!isWanted()) return;
                const fresh = open(player.trackId);
                fresh.isSilent = true;
                try {
                    await start(fresh, isWanted);
                    // Also where the listener has moved to meanwhile.
                    const position = positionMs(player);
                    if (position > 1000) await seekAndWait(fresh, position);
                    if (!isWanted()) throw new Superseded();
                    takeOver(fresh);
                    fresh.isSilent = false;
                    sound.apply();
                    return;
                } catch (error) {
                    close(fresh);
                    if (error instanceof Superseded) return;
                    failure = error;
                    note(`Spotify could not be started again: ${describe(error)}`);
                }
            }
            active = null;
            stopTimer();
            finished = player;
            post({ type: 'error', message: describe(failure) });
        } finally {
            isRestarting = false;
            // Paused, or resumed, meanwhile.
            if (active === player) {
                movedAt = performance.now();
                player.isStale = true;
            }
            postState();
        }
    };

    const takeStandby = (trackId) => {
        const player = standby;
        if (!player || player.trackId !== trackId || !isFresh(player)) return null;
        standby = null;
        return player;
    };

    const resume = async (player) => {
        if (player.isStale || (player.pausedAt && performance.now() - player.pausedAt > LongPauseMs)) {
            if (!isRestarting) await restart(player);
            return;
        }
        const position = positionMs(player);
        tell(player, 'resume');
        // The player has let go of a song that another device took over, and starts it from its beginning.
        if (await until(() => player.isPlaying || active !== player, StartMs) && active === player && position - positionMs(player) > 3000) {
            seekIn(player, position);
        }
    };

    let latest = null;

    window.__riseSpotify = {
        // Starts a track, at `startAt` in it.
        async load(requestId, trackId, startAt = 0) {
            const load = latest = {};
            const isWanted = () => latest === load;
            const requested = performance.now();
            const old = active;
            // Its reports are over, but its frame stays until the new one is heard.
            active = null;
            stopTimer();
            isRestarting = false;
            if (old) {
                close(finished);
                finished = old;
            }
            hush(finished);
            if (opening) close(opening);
            sound.stopFading();
            wantsSound = true;
            let player = takeStandby(trackId);
            if (!player && finished && finished.trackId === trackId && isFresh(finished)) player = finished;
            if (!player) {
                // Only one frame waits, and this song has just taken its place.
                close(standby);
                player = open(trackId);
            }
            const isPrepared = player.isRegistered;
            nextId = '';
            const begin = async () => {
                opening = player;
                player.seekTarget = -1;
                player.isSilent = startAt > 1000;
                sound.beforeSong();
                await start(player, isWanted);
                if (startAt > 1000) await seekAndWait(player, startAt);
                if (!isWanted()) throw new Superseded();
            };
            try {
                try {
                    await begin();
                } catch (error) {
                    if (!isWanted() || error instanceof Refused || error instanceof SignedOut) throw error;
                    note(`Spotify is starting the track again: ${describe(error)}`);
                    close(player);
                    player = open(trackId);
                    await begin();
                }
                takeOver(player);
                player.isSilent = false;
                sound.level(soundItem(player));
                sound.afterStart(true);
                const { track } = player;
                post({
                    type: 'loaded', requestId, startMs: performance.now() - requested, durationMs: durationMs(player),
                    title: track.title || track.name || '',
                    artist: (track.artists || []).map((artist) => artist.name).join(', '),
                    // The frame does not have the album.
                    album: '',
                    artworkUrl: '',
                    message: isPrepared ? 'It was ready.' : '',
                });
                postState();
            } catch (error) {
                close(player);
                if (opening === player) opening = null;
                if (isWanted()) sound.stopFading();
                post({ type: 'loadFailed', requestId, message: describe(error), final: error instanceof Refused || !navigator.onLine });
            }
        },
        // Opens the next song's frame once this one has settled. Best effort: load() opens what is not here.
        prepare(trackId) {
            nextId = trackId;
            // Nothing plays yet, so there is nothing to wait for.
            if (active || opening || (standby && standby.trackId === trackId && isFresh(standby))) return;
            close(standby);
            standby = open(trackId);
        },
        // The first song would wait for the browser's DRM module and Spotify's code. This opens the song that was played
        // last, without playing it.
        warmUp() {
            if (!active && !opening && !standby) standby = open(lastTrack());
        },
        play() {
            if (!active) return;
            wantsSound = true;
            movedAt = performance.now();
            resume(active);
        },
        pause() {
            if (!active) return;
            wantsSound = false;
            tell(active, 'pause');
        },
        seek(ms) {
            if (!active) return;
            sound.moved();
            movedAt = performance.now();
            seekIn(active, ms);
        },
        stop() {
            latest = null;
            nextId = '';
            wantsSound = false;
            isRestarting = false;
            stopTimer();
            close(opening);
            opening = null;
            const old = active || finished;
            active = finished = null;
            hush(old);
            // One frame stays, so that the next song starts quickly.
            if (standby) close(old);
            else if (old) standby = old;
        },
        async renew() {
            try { await renewSession(); } catch (error) { note(`The Spotify sign-in was not renewed: ${describe(error)}`); }
        },
        setVolume: (value) => sound.setVolume(value),
        setSmartVolume: (on) => sound.setSmartVolume(on),
        setCrossfade: (seconds) => sound.setCrossfade(seconds),
    };

    (async () => {
        await until(() => document.body, OpenMs);
        // The song that waits for this page is opened while the sign-in is renewed.
        const first = location.hash.slice(1);
        if (/^[A-Za-z0-9]{22}$/.test(first) && !standby) standby = open(first);
        try {
            const token = await renewSession();
            post({ type: 'ready' });
            checkAccount(token);
        } catch (error) {
            // Without a connection there is nothing to be had from the web app either.
            if (error instanceof TypeError || (error && error.name === 'TimeoutError')) post({ type: 'unreachable', message: describe(error) });
            else post({ type: 'signedOut', message: describe(error) });
            return;
        }
        // Kept from running out while the page is open. A wait of an hour would not count the time a computer sleeps.
        setInterval(() => { if (expiresAtMs - Date.now() < RenewBeforeMs) window.__riseSpotify.renew(); }, 60000);
    })();
})();
