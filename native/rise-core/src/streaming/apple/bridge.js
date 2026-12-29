// Connects Apple's own web player (MusicKit on music.apple.com) to Rise Media Player.
// Injected before the page's scripts run. Apple's player streams and decrypts the audio through the browser's
// licensed DRM module, exactly as it does in a browser tab; the app only sends commands and listens for state.
//
// It runs on one of two pages of music.apple.com. The light page is a small text file into which configure() loads
// MusicKit alone, which takes far less memory than Apple's web app. The web app is used when the saved sign-in needs
// renewing, or when the light page does not work; it starts MusicKit itself.
(() => {
    'use strict';
    if (window.top !== window || window.__riseAppleMusic) return;

    // Windows' web view, or the message handler of WebKit's on macOS and Linux.
    const app = window.chrome && window.chrome.webview ? window.chrome.webview : window.webkit.messageHandlers.rise;
    const post = (message) => app.postMessage(message);
    const finite = (value) => (Number.isFinite(value) ? value : 0);
    const describe = (error) => {
        const text = error && (error.message || error.errorCode || error.name);
        return text ? String(text) : 'Apple Music could not play this song.';
    };

    // The app keeps this page out of sight; it should never pause itself for being hidden.
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => false });
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
    document.addEventListener('visibilitychange', (event) => event.stopImmediatePropagation(), true);

    let music = null;

    // The listener's volume, the share of it that is heard while a song fades in or out, and how far smart volume turns
    // the song down.
    let volume = 1;
    let fade = 1;
    let songGain = 1;
    const applyVolume = () => {
        if (!warming) music.volume = volume * fade * songGain;
    };

    // The listener's speed. The browser forgets it with each song. A station may be live, so that stays as it is.
    let speed = 1;
    let keepsPitch = true;
    const applySpeed = () => {
        const rate = fades ? speed : 1;
        if (music.playbackRate !== rate) music.playbackRate = rate;
        for (const media of document.querySelectorAll('audio, video')) {
            media.preservesPitch = keepsPitch;
            if (media.playbackRate !== rate) media.playbackRate = rate;
        }
    };

    const lightPage = window.location.pathname === '/robots.txt';

    // MusicKit's own playhead can be rounded to the second. The audio element it plays through is exact, so its time is
    // used whenever it agrees with MusicKit (which also guards against picking up some other media on the page).
    const playheadSeconds = () => {
        const coarse = finite(music.currentPlaybackTime);
        for (const media of document.querySelectorAll('audio, video')) {
            const exact = finite(media.currentTime);
            if (!media.paused && exact > 0 && Math.abs(exact - coarse) < 1.5) return exact;
        }
        return coarse;
    };

    // The app's crossfade setting: a song fades in over its first seconds and out over its last. Only the player's
    // volume is used, so the two songs do not overlap. Stations are left alone: they may be live, with no end to fade to.
    const FadeStepMs = 50;
    let crossfadeSeconds = 0;
    let fades = false;
    let fadingIn = false;
    let fadeTimer = 0;

    const stopFading = () => {
        window.clearInterval(fadeTimer);
        fadeTimer = 0;
        fades = fadingIn = false;
        fade = 1;
    };

    // Works the fade out from the playhead alone, so pausing and seeking need nothing special. The timer only runs
    // while a fade is being heard.
    const updateFade = () => {
        let share = 1;
        if (fades && crossfadeSeconds > 0) {
            const position = playheadSeconds();
            const remaining = finite(music.currentPlaybackDuration) - position;
            if (position >= crossfadeSeconds) fadingIn = false;
            if (fadingIn) share = position / crossfadeSeconds;
            if (finite(music.currentPlaybackDuration) > 0) share = Math.min(share, remaining / crossfadeSeconds);
            share = Math.min(1, Math.max(0, share));
        }
        // Squared, because loudness is heard closer to that than to the plain volume.
        if (fade !== share * share) {
            fade = share * share;
            applyVolume();
        }
        const audible = share < 1 && music.isPlaying === true;
        if (audible && !fadeTimer) fadeTimer = window.setInterval(updateFade, FadeStepMs);
        if (!audible && fadeTimer) {
            window.clearInterval(fadeTimer);
            fadeTimer = 0;
        }
    };

    // Smart volume. Windows may play protected songs outside the browser's audio engine, so the page cannot hear them.
    // Apple's preview of the song, a plain file, is measured instead, and the song is turned down by the player's volume.
    // That cannot go above what the listener chose, so quiet songs are left as they are.
    const TargetLufs = -14;
    const LargestCutDb = -15;
    const EaseMs = 1000;
    const PreviewTimeoutMs = 20000;
    const LoudnessKey = 'rise-preview-loudness';
    const MaxLoudnessKept = 1000;

    let smartVolume = false;
    let levelledId = '';
    let easeTimer = 0;
    // Each measured song's loudness in LUFS, by id. Read from storage when first needed.
    let loudness = null;
    const measuring = new Map();

    const setSongGain = (gain) => {
        window.clearInterval(easeTimer);
        songGain = gain;
        applyVolume();
    };

    // For a song that is already heard: a sudden step would stand out.
    const easeSongGain = (target) => {
        window.clearInterval(easeTimer);
        const from = songGain;
        const since = performance.now();
        easeTimer = window.setInterval(() => {
            const share = Math.min(1, (performance.now() - since) / EaseMs);
            songGain = from * (target / from) ** share;
            applyVolume();
            if (share === 1) window.clearInterval(easeTimer);
        }, FadeStepMs);
    };

    const gainFor = (lufs) => 10 ** (Math.min(0, Math.max(LargestCutDb, TargetLufs - lufs)) / 20);

    const knownLoudness = () => {
        if (!loudness) {
            try { loudness = new Map(JSON.parse(window.localStorage.getItem(LoudnessKey)) || []); } catch { loudness = new Map(); }
        }
        return loudness;
    };

    // A song measured before, or while the last one played, is at the right level from its first note. Another one starts
    // at the listener's volume, and is turned down once its preview has been measured.
    const levelSong = async (item) => {
        const id = levelledId = item.id;
        const known = smartVolume ? knownLoudness().get(id) : undefined;
        setSongGain(known === undefined ? 1 : gainFor(known));
        if (!smartVolume || known !== undefined) return;
        const lufs = await measureSong(item);
        if (lufs !== null && smartVolume && levelledId === id) easeSongGain(gainFor(lufs));
    };

    // Gives null for a song without a usable preview. It then plays at the listener's volume.
    const measureSong = (item) => {
        const { id } = item;
        if (knownLoudness().has(id)) return Promise.resolve(knownLoudness().get(id));
        if (!measuring.has(id)) {
            measuring.set(id, measurePreview(item).catch(() => null).finally(() => measuring.delete(id)));
        }
        return measuring.get(id);
    };

    const previewOf = (item) => {
        const previews = item && item.attributes && item.attributes.previews;
        return (previews && previews[0] && previews[0].url) || '';
    };

    const measurePreview = async (item) => {
        const url = previewOf(item) || previewOf(await lookUp(item.id));
        if (!url) return null;
        const response = await fetch(url, { credentials: 'omit', priority: 'low', signal: AbortSignal.timeout(PreviewTimeoutMs) });
        if (!response.ok) return null;
        const audio = await new OfflineAudioContext(1, 1, MeterRate).decodeAudioData(await response.arrayBuffer());
        const lufs = integratedLoudness(audio);
        if (lufs === null) return null;
        const known = knownLoudness();
        known.set(item.id, Math.round(lufs * 100) / 100);
        if (known.size > MaxLoudnessKept) known.delete(known.keys().next().value);
        try { window.localStorage.setItem(LoudnessKey, JSON.stringify([...known])); } catch { /* Measured again after a restart. */ }
        return lufs;
    };

    // Integrated loudness as in ITU-R BS.1770, whose filters are given for 48 kHz. Blocks do not overlap, which makes no
    // difference that can be heard.
    const MeterRate = 48000;
    const BlockSamples = 0.4 * MeterRate;
    const integratedLoudness = (audio) => {
        const blocks = new Float64Array(Math.floor(audio.length / BlockSamples));
        for (let channel = 0; channel < Math.min(2, audio.numberOfChannels); channel++) addPower(audio.getChannelData(channel), blocks);
        const loudnessOf = (power) => -0.691 + 10 * Math.log10(power);
        const mean = (list) => list.reduce((sum, power) => sum + power, 0) / list.length;
        // Near-silent blocks, then those 10 LU below the rest, do not count.
        const audible = blocks.filter((power) => loudnessOf(power) > -70);
        if (audible.length === 0) return null;
        const threshold = loudnessOf(mean(audible)) - 10;
        return loudnessOf(mean(audible.filter((power) => loudnessOf(power) > threshold)));
    };

    // Adds one channel's power in each block, after the standard's two filters.
    const addPower = (samples, blocks) => {
        let x1 = 0, x2 = 0, y1 = 0, y2 = 0, z1 = 0, z2 = 0;
        for (let block = 0, i = 0; block < blocks.length; block++) {
            let sum = 0;
            for (const end = i + BlockSamples; i < end; i++) {
                const x = samples[i];
                const y = 1.53512485958697 * x - 2.69169618940638 * x1 + 1.19839281085285 * x2 + 1.69065929318241 * y1 - 0.73248077421585 * y2;
                const z = y - 2 * y1 + y2 + 1.99004745483398 * z1 - 0.99007225036621 * z2;
                x2 = x1; x1 = x; y2 = y1; y1 = y; z2 = z1; z1 = z;
                sum += z * z;
            }
            blocks[block] += sum / BlockSamples;
        }
    };

    const postState = () => {
        stateSentAt = performance.now();
        post({
            type: 'state',
            playing: music.isPlaying === true,
            positionMs: playheadSeconds() * 1000,
            durationMs: finite(music.currentPlaybackDuration) * 1000,
        });
    };

    // MusicKit reports the time several times a second. The app counts on by itself between reports, so it only needs
    // one now and then to stay exact. Playing, pausing and seeking are always reported at once.
    const TimeReportMs = 900;
    let stateSentAt = 0;
    let timeSeen = 0;
    const postTime = () => {
        const time = finite(music.currentPlaybackTime);
        const jumped = Math.abs(time - timeSeen) > 1.5;
        timeSeen = time;
        if (jumped || performance.now() - stateSentAt >= TimeReportMs) postState();
    };

    // The country of the listener's account, once Apple has said.
    let home = '';
    const findHome = async (instance) => {
        const answer = await instance.api.music('/v1/me/storefront');
        const found = answer && answer.data && answer.data.data && answer.data.data[0];
        if (found && /^[a-z]{2}$/.test(found.id)) home = found.id;
    };

    const postReady = () => {
        const authorized = music.isAuthorized === true;
        // The app keeps what the web app has renewed, so the light page can be used next time, and the listener's own
        // country, which the page they signed in on may not have been for.
        if (authorized) {
            post({
                type: 'session',
                developerToken: music.developerToken || '',
                userToken: music.musicUserToken || '',
                storefront: home,
            });
        }
        post({ type: 'ready', authorized });
    };

    // What is playing now, for the app's display and for spotting a preview clip.
    const describeItem = (item) => {
        const artwork = item.artwork || (item.attributes && item.attributes.artwork);
        return {
            title: item.title || '',
            artist: item.artistName || '',
            album: item.albumName || '',
            artworkUrl: artwork && artwork.url ? String(artwork.url).replace('{w}', '600').replace('{h}', '600') : '',
            catalogDurationMs: finite(item.playbackDuration),
        };
    };

    const attach = (instance) => {
        music = instance;
        volume = music.volume;
        // The app owns the queue: Apple's autoplay must not carry on with songs the app did not ask for.
        music.autoplayEnabled = false;
        const states = window.MusicKit.PlaybackStates || {};
        music.addEventListener('playbackStateDidChange', (event) => {
            postState();
            const state = event && event.state;
            if (state === states.ended || state === states.completed) post({ type: 'ended' });
        });
        music.addEventListener('playbackTimeDidChange', () => {
            postTime();
            if (crossfadeSeconds > 0) updateFade();
        });
        music.addEventListener('playbackDurationDidChange', postState);
        // A station picks each song itself; the app learns of each one here.
        music.addEventListener('nowPlayingItemDidChange', () => {
            if (!music.nowPlayingItem) return;
            if (!warming) levelSong(music.nowPlayingItem);
            post({ type: 'nowPlaying', ...describeItem(music.nowPlayingItem) });
        });
        music.addEventListener('mediaPlaybackError', (event) => {
            if (failStart) failStart(new Error(describe(event)));
            else post({ type: 'error', message: describe(event) });
        });
        music.addEventListener('authorizationStatusDidChange', postReady);
        postReady();
    };

    // On the web app's page for another country, MusicKit only plays previews. Gives true when the page of the
    // listener's own country is being opened instead, which is tried once.
    const MovedKey = 'rise-moved-to';
    const goesHome = async (instance) => {
        if (instance.isAuthorized !== true) return false;
        try {
            await findHome(instance);
            if (!home || home === instance.storefrontId) return false;
            if (window.sessionStorage.getItem(MovedKey) === home) return false;
            window.sessionStorage.setItem(MovedKey, home);
            post({ type: 'note', message: `Apple Music opened its page for ${instance.storefrontId}; going to the one for ${home}.` });
            window.location.replace(`/${home}/search`);
            return true;
        } catch {
            return false;
        }
    };

    // On the light page MusicKit is attached by configure() instead, once it is signed in.
    const waitForMusicKit = lightPage ? 0 : window.setInterval(() => {
        try {
            const instance = window.MusicKit && window.MusicKit.getInstance && window.MusicKit.getInstance();
            if (!instance) return;
            window.clearInterval(waitForMusicKit);
            goesHome(instance).then((leaves) => { if (!leaves) attach(instance); });
        } catch {
            // MusicKit is still starting.
        }
    }, 250);

    const MusicKitUrl = 'https://js-cdn.music.apple.com/musickit/v3/musickit.js';
    const LightStartMs = 15000;
    let configuring = false;

    const loadMusicKit = () => new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = MusicKitUrl;
        script.onload = resolve;
        script.onerror = () => reject(new Error('MusicKit could not be downloaded.'));
        document.head.appendChild(script);
    });

    // Begun as the page opens, not once the app has given it the sign-in.
    let musicKitScript = null;
    const musicKitLoaded = () => {
        musicKitScript = musicKitScript || loadMusicKit();
        return musicKitScript;
    };
    if (lightPage) document.addEventListener('DOMContentLoaded', () => { musicKitLoaded().catch(() => { }); }, { once: true });

    // Asks Apple directly, which can be done while MusicKit is still starting.
    const askApple = async (path, developerToken, userToken) => {
        const headers = { Authorization: `Bearer ${developerToken}`, 'Media-User-Token': userToken };
        const response = await fetch(`https://amp-api.music.apple.com${path}`, { headers, signal: AbortSignal.timeout(LightStartMs) });
        if (!response.ok) throw new Error(`Apple Music answered ${response.status}.`);
        return ((await response.json()).data || [])[0] || null;
    };

    const startMusicKit = async (developerToken, savedToken, storefront, songId) => {
        // The web app renews this cookie, so it can be newer than the token the app saved.
        const cookie = document.cookie.match(/(?:^|; )media-user-token=([^;]+)/);
        const userToken = cookie ? decodeURIComponent(cookie[1]) : savedToken;
        const homeAsked = askApple('/v1/me/storefront', developerToken, userToken).catch(() => null);
        if (songId) {
            askApple(`/v1/catalog/${storefront}/songs/${songId}`, developerToken, userToken)
                .then((item) => { if (item) prepared.set(songId, { item, at: performance.now() }); })
                .catch(() => { /* Looked up again when it is played. */ });
        }
        warmDrm();
        await musicKitLoaded();
        const instance = await window.MusicKit.configure({
            developerToken,
            app: { name: 'Rise Media Player', build: '1' },
            // MusicKit alone may choose 64 kbps; the web app asks for 256.
            bitrate: window.MusicKit.PlaybackBitrate.HIGH,
            suppressErrorDialog: true,
        });
        instance.musicUserToken = userToken;
        // MusicKit counts any token as signed in; only a request shows whether Apple still accepts it.
        const found = await homeAsked;
        if (found && /^[a-z]{2}$/.test(found.id)) home = found.id;
        else await findHome(instance);
        return instance;
    };

    // Runs a player command, reporting a failure instead of leaving a rejected promise behind.
    const run = (command) => {
        if (!music) return;
        try {
            const result = command();
            if (result && typeof result.catch === 'function') result.catch((error) => post({ type: 'error', message: describe(error) }));
        } catch (error) {
            post({ type: 'error', message: describe(error) });
        }
    };

    // Held until a song plays, which has keys of its own: once collected, the browser may shut its DRM module down again.
    let warmMediaKeys = null;

    // Starting a song leaves tens of megabytes behind that the browser is in no hurry to collect.
    const TidyAfterMs = 5000;
    let tidyTimer = 0;
    const tidyLater = () => {
        warmMediaKeys = null;
        if (typeof window.gc !== 'function') return;
        window.clearTimeout(tidyTimer);
        tidyTimer = window.setTimeout(() => window.gc({ type: 'major', execution: 'async' }), TidyAfterMs);
    };

    // Set while the warm-up plays a song silently. The listener's volume is put back when the warm-up ends.
    let warming = null;

    // MusicKit mixes up two queues that are set at the same time, so a real request waits for the warm-up's.
    const WarmQueueMs = 5000;
    let warmQueue = Promise.resolve();
    const warmQueueSettled = () =>
        Promise.race([warmQueue.catch(() => {}), new Promise((resolve) => setTimeout(resolve, WarmQueueMs))]);

    // Ends the warm-up now: a real request has arrived, so its song must not be paused or left silent.
    const endWarmUp = () => {
        if (!warming) return;
        warming = null;
        applyVolume();
    };

    // Starts the browser's DRM module, which takes several seconds the first time it is needed.
    let drmStart = null;
    const warmDrm = () => {
        drmStart = drmStart || startDrm();
        return drmStart;
    };
    const startDrm = async () => {
        const configurations = [{
            initDataTypes: ['cenc'],
            audioCapabilities: [{ contentType: 'audio/mp4; codecs="mp4a.40.2"' }],
        }];
        for (const keySystem of ['com.widevine.alpha', 'com.microsoft.playready']) {
            try {
                const access = await navigator.requestMediaKeySystemAccess(keySystem, configurations);
                warmMediaKeys = await access.createMediaKeys();
                return;
            } catch {
                // Not available here; try the next key system.
            }
        }
    };

    // A slow start is explained in the log: when the media element reached each stage, and the slowest requests
    // (host and path only; queries can carry tokens).
    const SlowStartMs = 2000;
    const mediaStages = ['encrypted', 'loadedmetadata', 'canplay', 'playing'];
    const watchStart = (since) => {
        const reached = {};
        const listeners = mediaStages.map((stage) => {
            const listener = () => { if (reached[stage] === undefined) reached[stage] = Math.round(performance.now() - since); };
            document.addEventListener(stage, listener, true);
            return [stage, listener];
        });
        return () => {
            for (const [stage, listener] of listeners) document.removeEventListener(stage, listener, true);
            const stages = mediaStages.map((stage) => `${stage} ${reached[stage] === undefined ? '-' : `+${reached[stage]} ms`}`).join(', ');
            const requests = performance.getEntriesByType('resource')
                .filter((entry) => entry.startTime >= since)
                .sort((a, b) => b.duration - a.duration)
                .slice(0, 5)
                .map((entry) => {
                    let name = entry.name;
                    try { const url = new URL(entry.name); name = url.host + url.pathname; } catch { }
                    return `${name.slice(0, 80)} ${Math.round(entry.duration)} ms at +${Math.round(entry.startTime - since)} ms`;
                })
                .join('; ');
            return `${stages}. Slowest requests: ${requests || 'none'}`;
        };
    };
    try { performance.setResourceTimingBufferSize(2000); } catch { }

    // MusicKit looks an id up in the catalog, where a song from the listener's own library (an upload, say) is not.
    // Such a song is read from the library first and queued as an item.
    const describeQueue = async (kind, id) => {
        if (kind !== 'song' || !id.startsWith('i.')) return { [kind]: id };
        const item = await lookUp(id);
        if (!item) throw new Error('This song is no longer in the library.');
        return { items: [item] };
    };

    const lookUp = async (id) => {
        const response = await music.api.music(id.startsWith('i.')
            ? `/v1/me/library/songs/${id}`
            : `/v1/catalog/${music.storefrontId}/songs/${id}`);
        return ((response && response.data && response.data.data) || [])[0] || null;
    };

    // Songs looked up before they are needed. Looking one up is a good part of the wait for it to start.
    const MaxPrepared = 4;
    const PreparedForMs = 30 * 60 * 1000;
    const prepared = new Map();
    const preparing = new Set();
    const takePrepared = (kind, id) => {
        const entry = kind === 'song' ? prepared.get(id) : null;
        prepared.delete(id);
        return entry && performance.now() - entry.at < PreparedForMs ? entry.item : null;
    };

    // Apple's web app keeps MusicKit to previews until it has a use for more, even for a subscriber.
    const playWholeSongs = () => {
        if (music.previewOnly && music.isAuthorized) music.previewOnly = false;
    };

    // Set while an item is being started. MusicKit reports some failures only as an event, and never finishes play().
    // It can also do neither, when a start cuts off the warm-up's.
    const StartMs = 10000;
    let failStart = null;
    const startOrFail = async (begin) => {
        let fail;
        const failed = new Promise((_, reject) => { fail = failStart = reject; });
        const timer = window.setTimeout(() => fail(new Error('Apple Music took too long to start this song.')), StartMs);
        try {
            return await Promise.race([begin(), failed]);
        } finally {
            window.clearTimeout(timer);
            if (failStart === fail) failStart = null;
        }
    };

    // Queues and starts an item. MusicKit accepts one it cannot play by queueing nothing and starting nothing, without
    // an error. Gives the time at which it was queued.
    const start = async (kind, queue) => {
        playWholeSongs();
        const queued = await startOrFail(async () => {
            await music.setQueue({ ...queue, startPlaying: false });
            const at = performance.now();
            if (music.nowPlayingItem) levelSong(music.nowPlayingItem);
            // Silent until the song has started, and faded in from there.
            if (kind === 'song' && crossfadeSeconds > 0) fade = 0;
            applyVolume();
            await music.play();
            return at;
        });
        if (!music.nowPlayingItem) throw new Error('Apple Music queued nothing for this item.');
        return queued;
    };

    // Why MusicKit would play a clip in place of the song, for the log. These are the things it looks at itself.
    const explainPreview = async (item) => {
        let subscription;
        try {
            const answer = await music.api.music('/v1/me/account', { meta: 'subscription' });
            const found = answer && answer.data && answer.data.meta && answer.data.meta.subscription;
            subscription = found ? `active ${found.active === true}` : 'not named';
        } catch (error) {
            subscription = `unknown (${describe(error)})`;
        }
        const protections = [];
        for (const [name, keySystem] of [['Widevine', 'com.widevine.alpha'], ['PlayReady', 'com.microsoft.playready']]) {
            try {
                await navigator.requestMediaKeySystemAccess(keySystem, [{
                    initDataTypes: ['cenc'],
                    audioCapabilities: [{ contentType: 'audio/mp4; codecs="mp4a.40.2"' }],
                }]);
                protections.push(name);
            } catch {
                // Not available here.
            }
        }
        return `subscription ${subscription}, authorized ${music.isAuthorized === true}, playable ${item.isPlayable === true}, `
            + `previews only ${music.previewOnly === true}, protection ${protections.join(' and ') || 'none'}`;
    };

    const PreviewMarginMs = 10000;

    // The newest load, so an older one that fails late does not start its song over it.
    let latestLoad = null;

    window.__riseAppleMusic = {
        // Starts MusicKit on the light page. Any failure is reported as not signed in, and the app then uses the web app.
        // `songId` is a song that already waits to be played, from the catalog of `storefront`.
        async configure(developerToken, userToken, storefront, songId) {
            if (!lightPage || configuring) return;
            configuring = true;
            try {
                const timeout = new Promise((_, reject) =>
                    setTimeout(() => reject(new Error('MusicKit took too long to start.')), LightStartMs));
                attach(await Promise.race([startMusicKit(developerToken, userToken, storefront, songId), timeout]));
            } catch (error) {
                post({ type: 'ready', authorized: false, message: describe(error) });
            }
        },
        // Looks the next song up, and measures it for smart volume, while this one plays. Best effort: load() looks up what is not here.
        async prepare(id) {
            if (!music || prepared.has(id) || preparing.has(id)) return;
            preparing.add(id);
            try {
                const item = await lookUp(id);
                if (!item) return;
                prepared.set(id, { item, at: performance.now() });
                if (prepared.size > MaxPrepared) prepared.delete(prepared.keys().next().value);
                if (smartVolume) await measureSong(item);
            } catch {
                // Looked up again when it is played.
            } finally {
                preparing.delete(id);
            }
        },
        // kind is 'song' or 'station'.
        async load(requestId, kind, id) {
            const load = latestLoad = {};
            try {
                if (kind !== 'song' && kind !== 'station') throw new Error('Unknown item kind.');
                stopFading();
                endWarmUp();
                await warmQueueSettled();
                music.autoplayEnabled = false;
                performance.clearResourceTimings();
                const requested = performance.now();
                const finishWatching = watchStart(requested);
                const ready = takePrepared(kind, id);
                let queued;
                try {
                    queued = await start(kind, ready ? { items: [ready] } : await describeQueue(kind, id));
                } catch (error) {
                    // A second try, with the song looked up now; unless another was asked for meanwhile. The first can fail
                    // on a licence when it cuts off the warm-up.
                    if (load !== latestLoad) throw error;
                    post({ type: 'note', message: `Apple Music is starting the ${kind} again: ${describe(error)}` });
                    queued = await start(kind, await describeQueue(kind, id));
                }
                fades = kind === 'song';
                fadingIn = fades && crossfadeSeconds > 0;
                applySpeed();
                updateFade();
                const started = performance.now();
                const diagnostics = finishWatching();
                const item = music.nowPlayingItem || {};
                const heard = finite(music.currentPlaybackDuration) * 1000;
                if (heard > 0 && finite(item.playbackDuration) - heard > PreviewMarginMs) {
                    explainPreview(item).then((reason) => post({ type: 'note', message: `Apple Music plays ${Math.round(heard / 1000)} s of a ${Math.round(item.playbackDuration / 1000)} s song: ${reason}` }));
                }
                post({
                    type: 'loaded',
                    requestId,
                    queueMs: queued - requested,
                    startMs: started - queued,
                    diagnostics: started - requested > SlowStartMs ? diagnostics : '',
                    ...describeItem(item),
                });
                postState();
                tidyLater();
            } catch (error) {
                stopFading();
                run(applyVolume);
                post({ type: 'loadFailed', requestId, message: describe(error) });
            }
        },
        // The first song waits several seconds for the browser's DRM module and Apple's licence and playback code,
        // which only fully start once something plays. So the warm-up plays the listener's most recently played song
        // with the volume at zero, and pauses it as soon as audio starts: the song they last heard, so their history
        // gains nothing new. A real request arriving meanwhile ends the warm-up and keeps its own song and volume. One
        // that came before is already loading, though not playing yet, and does the warming itself.
        async warmUp() {
            const started = performance.now();
            const report = (message) => post({ type: 'warmedUp', startMs: performance.now() - started, message });
            const isNeeded = () => !latestLoad && !music.isPlaying && !warming;
            await warmDrm();
            if (!isNeeded()) return report('skipped: already in use');
            try {
                const recent = await music.api.music('/v1/me/recent/played/tracks', { types: 'songs', limit: 5 });
                const items = (recent && recent.data && recent.data.data) || [];
                const song = items.map((item) => (item.attributes && item.attributes.playParams && item.attributes.playParams.catalogId)
                    || (item.type === 'songs' ? item.id : null)).find(Boolean);
                if (!song) return report('skipped: no recently played song');
                if (!isNeeded()) return report('skipped: already in use');
                const token = warming = {};
                music.volume = 0;
                playWholeSongs();
                warmQueue = Promise.resolve(music.setQueue({ song, startPlaying: false }));
                await warmQueue;
                if (warming !== token) return report('ended early by a request');
                await Promise.race([music.play(), new Promise((resolve) => setTimeout(resolve, 20000))]);
                if (warming !== token) return report('ended early by a request');
                music.pause();
                await music.seekToTime(0);
                endWarmUp();
                return report(`played and paused song ${song}`);
            } catch (error) {
                endWarmUp();
                return report(`failed: ${describe(error)}`);
            }
        },
        play: () => run(() => music.play()),
        pause: () => run(() => music.pause()),
        skip: () => run(() => music.skipToNextItem()),
        stop: () => run(() => music.stop()),
        // A song that was moved within is already being listened to, so it is not faded in any more.
        seek: (seconds) => run(() => { fadingIn = false; return music.seekToTime(seconds); }),
        // During the warm-up the new volume is kept for when it ends, so the warm-up stays silent.
        setVolume: (value) => run(() => { volume = value; applyVolume(); }),
        setSmartVolume(on) {
            if (on === smartVolume) return;
            smartVolume = on;
            if (music && music.nowPlayingItem && !warming) levelSong(music.nowPlayingItem);
        },
        setSpeed: (rate, preservesPitch) => run(() => { speed = rate; keepsPitch = preservesPitch; applySpeed(); }),
        // 0 turns the fades off, also for the song that is playing.
        setCrossfade: (seconds) => run(() => { crossfadeSeconds = seconds; updateFade(); }),
    };
})();
