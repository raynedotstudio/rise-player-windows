// Connects Apple's own web player (MusicKit on music.apple.com) to Rise Media Player.
// Injected before the page's scripts run. Apple's player streams and decrypts the audio through the browser's
// licensed DRM module, exactly as it does in a browser tab; the app only sends commands and listens for state.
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

    const postState = () => post({
        type: 'state',
        playing: music.isPlaying === true,
        positionMs: playheadSeconds() * 1000,
        durationMs: finite(music.currentPlaybackDuration) * 1000,
    });

    const postReady = () => post({ type: 'ready', authorized: music.isAuthorized === true });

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
        // The app owns the queue: Apple's autoplay must not carry on with songs the app did not ask for.
        music.autoplayEnabled = false;
        const states = window.MusicKit.PlaybackStates || {};
        music.addEventListener('playbackStateDidChange', (event) => {
            postState();
            const state = event && event.state;
            if (state === states.ended || state === states.completed) post({ type: 'ended' });
        });
        music.addEventListener('playbackTimeDidChange', postState);
        music.addEventListener('playbackDurationDidChange', postState);
        // A station picks each song itself; the app learns of each one here.
        music.addEventListener('nowPlayingItemDidChange', () => {
            if (music.nowPlayingItem) post({ type: 'nowPlaying', ...describeItem(music.nowPlayingItem) });
        });
        music.addEventListener('mediaPlaybackError', (event) => post({ type: 'error', message: describe(event) }));
        music.addEventListener('authorizationStatusDidChange', postReady);
        postReady();
    };

    const waitForMusicKit = window.setInterval(() => {
        try {
            const instance = window.MusicKit && window.MusicKit.getInstance && window.MusicKit.getInstance();
            if (!instance) return;
            window.clearInterval(waitForMusicKit);
            attach(instance);
        } catch {
            // MusicKit is still starting.
        }
    }, 250);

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

    // Set while the warm-up plays a song silently. volume is the listener's, put back when the warm-up ends.
    let warming = null;

    // Ends the warm-up now: a real request has arrived, so its song must not be paused or left silent.
    const endWarmUp = () => {
        if (!warming) return;
        music.volume = warming.volume;
        warming = null;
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

    window.__riseAppleMusic = {
        // kind is 'song' or 'station'.
        async load(requestId, kind, id) {
            try {
                if (kind !== 'song' && kind !== 'station') throw new Error('Unknown item kind.');
                endWarmUp();
                music.autoplayEnabled = false;
                performance.clearResourceTimings();
                const requested = performance.now();
                const finishWatching = watchStart(requested);
                await music.setQueue({ [kind]: id, startPlaying: false });
                const queued = performance.now();
                await music.play();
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
                const token = warming = { volume: music.volume };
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
        seek: (seconds) => run(() => music.seekToTime(seconds)),
        // During the warm-up the new volume is kept for when it ends, so the warm-up stays silent.
        setVolume: (volume) => run(() => { if (warming) warming.volume = volume; else music.volume = volume; }),
    };
})();
