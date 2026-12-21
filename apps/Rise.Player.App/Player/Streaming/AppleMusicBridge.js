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

    // Starts the browser's DRM module, which takes several seconds the first time it is needed.
    const warmDrm = async () => {
        const configurations = [{
            initDataTypes: ['cenc'],
            audioCapabilities: [{ contentType: 'audio/mp4; codecs="mp4a.40.2"' }],
        }];
        for (const keySystem of ['com.widevine.alpha', 'com.microsoft.playready']) {
            try {
                const access = await navigator.requestMediaKeySystemAccess(keySystem, configurations);
                await access.createMediaKeys();
                return;
            } catch {
                // Not available here; try the next key system.
            }
        }
    };

    window.__riseAppleMusic = {
        // kind is 'song' or 'station'.
        async load(requestId, kind, id) {
            try {
                if (kind !== 'song' && kind !== 'station') throw new Error('Unknown item kind.');
                music.autoplayEnabled = false;
                const requested = performance.now();
                await music.setQueue({ [kind]: id, startPlaying: false });
                const queued = performance.now();
                await music.play();
                const item = music.nowPlayingItem || {};
                post({
                    type: 'loaded',
                    requestId,
                    queueMs: queued - requested,
                    startMs: performance.now() - queued,
                    ...describeItem(item),
                });
                postState();
            } catch (error) {
                post({ type: 'loadFailed', requestId, message: describe(error) });
            }
        },
        // The first song waits for the browser's DRM module and for MusicKit to load its playback code. Both start
        // here, ahead of time: the DRM module directly, and the playback code by queueing (never playing) a chart song,
        // which adds nothing to the listener's history.
        async warmUp() {
            await warmDrm();
            try {
                const charts = await music.api.music(`/v1/catalog/${music.storefrontId}/charts`, { types: 'songs', limit: 1 });
                const chart = charts && charts.data && charts.data.results && charts.data.results.songs;
                const song = chart && chart[0] && chart[0].data && chart[0].data[0];
                if (song && !music.isPlaying) await music.setQueue({ song: song.id, startPlaying: false });
            } catch {
                // Warming is best-effort.
            }
        },
        play: () => run(() => music.play()),
        pause: () => run(() => music.pause()),
        skip: () => run(() => music.skipToNextItem()),
        stop: () => run(() => music.stop()),
        seek: (seconds) => run(() => music.seekToTime(seconds)),
        setVolume: (volume) => run(() => { music.volume = volume; }),
    };
})();
