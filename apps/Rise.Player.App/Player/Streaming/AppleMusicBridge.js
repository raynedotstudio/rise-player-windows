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

    const post = (message) => window.chrome.webview.postMessage(message);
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

    // The listener's volume, and the share of it that is heard while a song fades in or out.
    let volume = 1;
    let fade = 1;
    const applyVolume = () => { if (!warming) music.volume = volume * fade; };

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

    const postState = () => post({
        type: 'state',
        playing: music.isPlaying === true,
        positionMs: playheadSeconds() * 1000,
        durationMs: finite(music.currentPlaybackDuration) * 1000,
    });

    const postReady = () => {
        const authorized = music.isAuthorized === true;
        // The web app has just renewed the sign-in. The app keeps it, so the light page can be used next time.
        if (authorized && !lightPage) {
            post({
                type: 'session',
                developerToken: music.developerToken || '',
                userToken: music.musicUserToken || '',
                storefront: music.storefrontId || '',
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
            postState();
            if (crossfadeSeconds > 0) updateFade();
        });
        music.addEventListener('playbackDurationDidChange', postState);
        // A station picks each song itself; the app learns of each one here.
        music.addEventListener('nowPlayingItemDidChange', () => {
            if (music.nowPlayingItem) post({ type: 'nowPlaying', ...describeItem(music.nowPlayingItem) });
        });
        music.addEventListener('mediaPlaybackError', (event) => post({ type: 'error', message: describe(event) }));
        music.addEventListener('authorizationStatusDidChange', postReady);
        postReady();
    };

    // On the light page MusicKit is attached by configure() instead, once it is signed in.
    const waitForMusicKit = lightPage ? 0 : window.setInterval(() => {
        try {
            const instance = window.MusicKit && window.MusicKit.getInstance && window.MusicKit.getInstance();
            if (!instance) return;
            window.clearInterval(waitForMusicKit);
            attach(instance);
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

    const startMusicKit = async (developerToken, userToken) => {
        await loadMusicKit();
        const instance = await window.MusicKit.configure({
            developerToken,
            app: { name: 'Rise Media Player', build: '1' },
            // MusicKit alone may choose 64 kbps; the web app asks for 256.
            bitrate: window.MusicKit.PlaybackBitrate.HIGH,
            suppressErrorDialog: true,
        });
        // The web app renews this cookie, so it can be newer than the token the app saved.
        const cookie = document.cookie.match(/(?:^|; )media-user-token=([^;]+)/);
        instance.musicUserToken = cookie ? decodeURIComponent(cookie[1]) : userToken;
        // MusicKit counts any token as signed in; only a request shows whether Apple still accepts it.
        await instance.api.music('/v1/me/storefront');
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

    // Held for the page's lifetime: once collected, the browser may shut its DRM module down again.
    let warmMediaKeys = null;

    // Set while the warm-up plays a song silently. The listener's volume is put back when the warm-up ends.
    let warming = null;

    // Ends the warm-up now: a real request has arrived, so its song must not be paused or left silent.
    const endWarmUp = () => {
        if (!warming) return;
        warming = null;
        applyVolume();
    };

    // Starts the browser's DRM module, which takes several seconds the first time it is needed.
    const warmDrm = async () => {
        if (warmMediaKeys) return;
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
        const response = await music.api.music(`/v1/me/library/songs/${id}`);
        const items = (response && response.data && response.data.data) || [];
        if (items.length === 0) throw new Error('This song is no longer in the library.');
        return { items };
    };

    window.__riseAppleMusic = {
        // Starts MusicKit on the light page. Any failure is reported as not signed in, and the app then uses the web app.
        async configure(developerToken, userToken) {
            if (!lightPage || configuring) return;
            configuring = true;
            try {
                const timeout = new Promise((_, reject) =>
                    setTimeout(() => reject(new Error('MusicKit took too long to start.')), LightStartMs));
                attach(await Promise.race([startMusicKit(developerToken, userToken), timeout]));
            } catch (error) {
                post({ type: 'ready', authorized: false, message: describe(error) });
            }
        },
        // kind is 'song' or 'station'.
        async load(requestId, kind, id) {
            try {
                if (kind !== 'song' && kind !== 'station') throw new Error('Unknown item kind.');
                stopFading();
                endWarmUp();
                music.autoplayEnabled = false;
                performance.clearResourceTimings();
                const requested = performance.now();
                const finishWatching = watchStart(requested);
                await music.setQueue({ ...await describeQueue(kind, id), startPlaying: false });
                const queued = performance.now();
                // Silent until the song has started, and faded in from there.
                if (kind === 'song' && crossfadeSeconds > 0) fade = 0;
                applyVolume();
                await music.play();
                // MusicKit accepts an item it cannot play by queueing nothing and starting nothing, without an error.
                if (!music.nowPlayingItem) throw new Error('Apple Music queued nothing for this item.');
                fades = kind === 'song';
                fadingIn = fades && crossfadeSeconds > 0;
                updateFade();
                const started = performance.now();
                const diagnostics = finishWatching();
                const item = music.nowPlayingItem || {};
                post({
                    type: 'loaded',
                    requestId,
                    queueMs: queued - requested,
                    startMs: started - queued,
                    diagnostics: started - requested > SlowStartMs ? diagnostics : '',
                    ...describeItem(item),
                });
                postState();
            } catch (error) {
                stopFading();
                run(applyVolume);
                post({ type: 'loadFailed', requestId, message: describe(error) });
            }
        },
        // The first song waits several seconds for the browser's DRM module and Apple's licence and playback code,
        // which only fully start once something plays. So the warm-up plays the listener's most recently played song
        // with the volume at zero, and pauses it as soon as audio starts: the song they last heard, so their history
        // gains nothing new. A real request arriving meanwhile ends the warm-up and keeps its own song and volume.
        async warmUp() {
            const started = performance.now();
            const report = (message) => post({ type: 'warmedUp', startMs: performance.now() - started, message });
            await warmDrm();
            if (music.isPlaying || warming) return report('skipped: already playing');
            try {
                const recent = await music.api.music('/v1/me/recent/played/tracks', { types: 'songs', limit: 5 });
                const items = (recent && recent.data && recent.data.data) || [];
                const song = items.map((item) => (item.attributes && item.attributes.playParams && item.attributes.playParams.catalogId)
                    || (item.type === 'songs' ? item.id : null)).find(Boolean);
                if (!song) return report('skipped: no recently played song');
                if (music.isPlaying || warming) return report('skipped: already playing');
                const token = warming = {};
                music.volume = 0;
                await music.setQueue({ song, startPlaying: false });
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
        // 0 turns the fades off, also for the song that is playing.
        setCrossfade: (seconds) => run(() => { crossfadeSeconds = seconds; updateFade(); }),
    };
})();
