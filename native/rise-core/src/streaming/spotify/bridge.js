// Connects Spotify's own web player (open.spotify.com) to Rise Media Player.
// Injected before the page's scripts run. Spotify's player streams and decrypts the audio through the browser's
// licensed DRM module, exactly as it does in a browser tab; the app only sends commands and listens for state.
// A track is started on this page's own player (the Spotify Connect device it registers for itself) with one Spotify
// Web API request. Everything after that stays inside the page: play, pause and seek go through the page's own media
// controls (its Media Session handlers), and position, duration and the track's details are read from what the page
// reports to the browser. No other device is ever controlled, and Spotify's rate-limited Web API is barely used.
(() => {
    'use strict';
    if (window.top !== window || window.__riseSpotify) return;

    // Windows' web view, or the message handler of WebKit's on macOS and Linux.
    const app = window.chrome && window.chrome.webview ? window.chrome.webview : window.webkit.messageHandlers.rise;
    const post = (message) => app.postMessage(message);
    const finite = (value) => (Number.isFinite(value) ? value : 0);
    const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
    const describe = (error) => {
        const text = error && (error.message || error.name);
        return text ? String(text) : 'Spotify could not play this track.';
    };

    // The app keeps this page out of sight; it should never pause itself for being hidden.
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => false });
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
    document.addEventListener('visibilitychange', (event) => event.stopImmediatePropagation(), true);

    const ApiBase = 'https://api.spotify.com/v1';
    const ReadyTimeoutMs = 25000;
    const StartTimeoutMs = 20000;
    // A wait Spotify asks for longer than this fails the request, so the song can play from another source.
    const LongestRetryWaitMs = 8000;
    const originalFetch = window.fetch.bind(window);

    const auth = { token: '', clientToken: '', expiresAtMs: 0 };
    let deviceId = '';
    // Null until known; false once full tracks are known not to play here.
    let available = null;
    let unavailableReason = '';
    let readyPosted = false;
    // The listener's volume (0 to 1), applied to the page's audio.
    let volume = 1;
    // Spotify asked for no requests before this time (performance.now()).
    let rateLimitedUntil = 0;

    // ---- What the page itself does: its token and its playback device --------------------------------------------

    const PremiumReason = 'Spotify Premium is needed to play full songs.';
    const markUnavailable = (reason) => {
        if (available === false) return;
        available = false;
        unavailableReason = reason;
        post({ type: 'unavailable', message: reason, premiumRequired: reason === PremiumReason });
    };

    const checkReady = () => {
        if (readyPosted || available === false || !auth.token || !deviceId) return;
        readyPosted = true;
        post({ type: 'ready' });
    };

    const setToken = (token, expiresAtMs) => {
        if (!token || token === auth.token) return;
        auth.token = token;
        if (expiresAtMs) auth.expiresAtMs = expiresAtMs;
        post({ type: 'token', accessToken: token, clientToken: auth.clientToken, expiresAtMs: auth.expiresAtMs });
        checkReady();
    };

    const readHeader = (headers, name) => {
        if (!headers) return '';
        if (typeof headers.get === 'function') return headers.get(name) || '';
        if (Array.isArray(headers)) {
            const pair = headers.find(([key]) => String(key).toLowerCase() === name);
            return pair ? String(pair[1]) : '';
        }
        const key = Object.keys(headers).find((candidate) => candidate.toLowerCase() === name);
        return key ? String(headers[key]) : '';
    };

    const noteHeaders = (headers) => {
        const clientToken = readHeader(headers, 'client-token');
        if (clientToken) auth.clientToken = clientToken.trim();
        const authorization = readHeader(headers, 'authorization');
        if (authorization.toLowerCase().startsWith('bearer ')) setToken(authorization.slice(7).trim(), 0);
    };

    // The page registers itself as a playback device; its id is what tracks are started on.
    const noteDeviceRegistration = (url, body) => {
        if (!url.includes('/track-playback/v1/devices') || typeof body !== 'string') return;
        try {
            const registered = JSON.parse(body);
            const id = registered && registered.device && registered.device.device_id;
            if (id && id !== deviceId) {
                deviceId = String(id);
                checkReady();
            }
        } catch {
            // Not a registration body.
        }
    };

    const noteTokenResponse = (url, response) => {
        if (!url.includes('/api/token')) return;
        response.clone().json().then((data) => {
            if (data && !data.isAnonymous && data.accessToken) setToken(data.accessToken, finite(data.accessTokenExpirationTimestampMs));
        }).catch(() => { });
    };

    window.fetch = function (input, init) {
        let url = '';
        try {
            url = typeof input === 'string' ? input : (input && input.url) || '';
            noteHeaders(init && init.headers);
            if (input && typeof input === 'object' && input.headers) noteHeaders(input.headers);
            if (init && (init.method || '').toUpperCase() === 'POST') noteDeviceRegistration(url, init.body);
        } catch {
            // Never get in the page's way.
        }
        const result = originalFetch(input, init);
        result.then((response) => {
            noteTokenResponse(url, response);
            noteProduct(url, response);
        }).catch(() => { });
        return result;
    };

    const originalOpen = XMLHttpRequest.prototype.open;
    const originalSetHeader = XMLHttpRequest.prototype.setRequestHeader;
    const originalSend = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function (method, url) {
        this.__riseRequest = { method: String(method || '').toUpperCase(), url: String(url || '') };
        return originalOpen.apply(this, arguments);
    };
    XMLHttpRequest.prototype.setRequestHeader = function (name, value) {
        try { noteHeaders({ [String(name)]: String(value) }); } catch { }
        return originalSetHeader.apply(this, arguments);
    };
    XMLHttpRequest.prototype.send = function (body) {
        try {
            const request = this.__riseRequest;
            if (request && request.method === 'POST') noteDeviceRegistration(request.url, body);
        } catch { }
        return originalSend.apply(this, arguments);
    };

    // Full tracks need the browser's Widevine module, which Spotify's protected audio requires.
    const checkProtectedPlayback = async () => {
        const configurations = [{
            initDataTypes: ['cenc'],
            audioCapabilities: [
                { contentType: 'audio/mp4; codecs="mp4a.40.2"' },
                { contentType: 'audio/webm; codecs="opus"' },
            ],
        }];
        try {
            await navigator.requestMediaKeySystemAccess('com.widevine.alpha', configurations);
        } catch {
            markUnavailable("This PC's web runtime can't play Spotify's protected audio.");
        }
    };
    checkProtectedPlayback();

    // The page loads the account's plan for itself; a plan other than Premium cannot play full tracks here.
    const readProduct = (url, data) => {
        if (!data || typeof data !== 'object') return '';
        const account = data.data && data.data.me && data.data.me.account;
        if (account && typeof account.product === 'string') return account.product;
        if (url.includes('product_state')) return String(data.product || data.type || data.catalogue || '');
        return '';
    };
    const noteProduct = (url, response) => {
        if (!/pathfinder|product_state/.test(url) || !response.ok) return;
        response.clone().json().then((data) => {
            const product = readProduct(url, data);
            if (product && !/premium/i.test(product)) markUnavailable(PremiumReason);
        }).catch(() => { });
    };

    // ---- Spotify Web API, with the page's own token: used only to start a track ------------------------------------

    class ApiError extends Error {
        constructor(status, reason, message) {
            super(message);
            this.status = status;
            this.reason = reason;
        }
    }

    const rateLimited = () => new ApiError(429, 'RATE_LIMITED', 'Spotify is limiting requests right now.');

    const waitForNewToken = async (stale, timeoutMs) => {
        const until = performance.now() + timeoutMs;
        while (auth.token === stale && performance.now() < until) await delay(250);
        return auth.token !== stale;
    };

    const api = async (method, path, body) => {
        for (let attempt = 0; attempt < 3; attempt++) {
            if (performance.now() < rateLimitedUntil) throw rateLimited();
            const token = auth.token;
            const response = await originalFetch(ApiBase + path, {
                method,
                headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
                body: body === undefined ? undefined : JSON.stringify(body),
            });
            // The page renews its token by itself; a request made just before it did is tried once more.
            if (response.status === 401 && attempt === 0 && await waitForNewToken(token, 10000)) continue;
            // Spotify says how long to wait; a short wait is waited out, a long one fails at once (and until it ends).
            if (response.status === 429) {
                const waitMs = Math.max(1, finite(Number(response.headers.get('Retry-After')))) * 1000;
                rateLimitedUntil = performance.now() + waitMs;
                if (waitMs > LongestRetryWaitMs || attempt === 2) throw rateLimited();
                await delay(waitMs);
                continue;
            }
            if (response.status === 202 || response.status === 204) return null;
            const text = await response.text();
            let data = null;
            try { data = text ? JSON.parse(text) : null; } catch { }
            if (response.ok) return data;
            const error = (data && data.error) || {};
            throw new ApiError(response.status, error.reason || '', error.message || `Spotify answered ${response.status}.`);
        }
        throw new ApiError(401, '', 'Spotify needs you to sign in again.');
    };

    const onThisDevice = (path) => `${path}${path.includes('?') ? '&' : '?'}device_id=${encodeURIComponent(deviceId)}`;

    const whenReady = async () => {
        const until = performance.now() + ReadyTimeoutMs;
        while (performance.now() < until) {
            if (available === false) throw new Error(unavailableReason);
            if (auth.token && deviceId) return;
            await delay(200);
        }
        if (!auth.token) throw new Error('Spotify needs you to sign in again.');
        markUnavailable("Spotify's player didn't start here, so full songs can't play.");
        throw new Error(unavailableReason);
    };

    // A refused start says why: an account without Premium, or a player Spotify no longer knows.
    const explain = (error) => {
        if (error instanceof ApiError && error.reason === 'PREMIUM_REQUIRED') {
            markUnavailable(PremiumReason);
            return unavailableReason;
        }
        if (error instanceof ApiError && error.status === 404) {
            deviceId = '';
            readyPosted = false;
            return "Spotify's player restarted. Try again in a moment.";
        }
        return describe(error);
    };

    // ---- The page's own player, as the browser sees it ----------------------------------------------------------------

    // The page's Media Session handlers are its own play, pause and seek controls.
    const handlers = {};
    const session = navigator.mediaSession;
    if (session && typeof session.setActionHandler === 'function') {
        const originalSetActionHandler = session.setActionHandler.bind(session);
        session.setActionHandler = (action, handler) => {
            handlers[action] = handler;
            return originalSetActionHandler(action, handler);
        };
    }

    // The page reports the track's position and length to the browser whenever it changes.
    let positionState = null;
    if (session && typeof session.setPositionState === 'function') {
        const originalSetPositionState = session.setPositionState.bind(session);
        session.setPositionState = (state) => {
            positionState = state && Number.isFinite(state.duration)
                ? { durationMs: state.duration * 1000, positionMs: finite(state.position) * 1000, rate: finite(state.playbackRate) || 1, at: performance.now() }
                : null;
            onPageChanged();
            return originalSetPositionState(state);
        };
    }

    // The page names the track it plays; a new name means it has moved on to another track.
    const metadataProperty = window.MediaSession && Object.getOwnPropertyDescriptor(MediaSession.prototype, 'metadata');
    if (metadataProperty && metadataProperty.set) {
        Object.defineProperty(MediaSession.prototype, 'metadata', {
            configurable: true,
            enumerable: metadataProperty.enumerable,
            get() { return metadataProperty.get.call(this); },
            set(value) {
                metadataProperty.set.call(this, value);
                onPageChanged();
            },
        });
    }

    const nowPlaying = () => {
        const metadata = session && session.metadata;
        if (!metadata || !metadata.title) return null;
        const artwork = Array.from(metadata.artwork || [])
            .map((image) => ({ src: image.src, size: finite(parseInt(String(image.sizes || '').split('x')[0], 10)) }))
            .sort((a, b) => b.size - a.size)[0];
        return {
            title: metadata.title || '',
            artist: metadata.artist || '',
            album: metadata.album || '',
            artworkUrl: (artwork && artwork.src) || '',
            key: `${metadata.title}\n${metadata.artist}\n${metadata.album}`,
        };
    };

    // The page's audio element; its volume is the listener's, whatever the page's own slider says.
    let media = null;
    const volumeProperty = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'volume');
    const applyVolume = () => {
        if (media) volumeProperty.set.call(media, Math.min(1, Math.max(0, volume)));
    };
    const adopt = (element) => {
        if (element.__riseWatched) {
            media = element;
            return;
        }
        element.__riseWatched = true;
        media = element;
        Object.defineProperty(element, 'volume', {
            configurable: true,
            get: () => volumeProperty.get.call(element),
            set: () => applyVolume(),
        });
        applyVolume();
        for (const event of ['playing', 'pause', 'ended', 'seeked', 'durationchange', 'emptied']) {
            element.addEventListener(event, () => {
                if (element === media) onPageChanged(event);
            });
        }
    };
    const originalPlay = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function () {
        try { adopt(this); } catch { }
        return originalPlay.apply(this, arguments);
    };

    const isPlaying = () => !!media && !media.paused && !media.ended;

    const durationMs = () => {
        if (positionState && positionState.durationMs > 0) return positionState.durationMs;
        return media && Number.isFinite(media.duration) ? media.duration * 1000 : 0;
    };

    const positionMs = () => {
        if (positionState) {
            const elapsed = isPlaying() ? (performance.now() - positionState.at) * positionState.rate : 0;
            return Math.min(positionState.positionMs + elapsed, positionState.durationMs || Infinity);
        }
        return media ? finite(media.currentTime) * 1000 : 0;
    };

    // ---- The track the app asked for ---------------------------------------------------------------------------------

    // The track being started ({ requestId, since, previousKey }) and the one playing for the app ({ key }).
    let starting = null;
    let current = null;
    let stateTimer = 0;

    const postState = () => {
        if (!current) return;
        post({ type: 'state', playing: isPlaying(), positionMs: positionMs(), durationMs: durationMs() });
    };

    const pauseHere = () => {
        if (handlers.pause) {
            try { handlers.pause({ action: 'pause' }); return; } catch { }
        }
        if (deviceId) api('PUT', onThisDevice('/me/player/pause')).catch(() => { });
    };

    const finish = (type, message) => {
        if (!current) return;
        current = null;
        clearInterval(stateTimer);
        post(message ? { type, message } : { type });
        // Spotify would carry on with songs of its own choosing; the app owns the queue.
        if (type === 'ended') pauseHere();
    };

    // Called for every change the page reports. Decides when a requested track has started, and when it has ended.
    const onPageChanged = (event) => {
        const track = nowPlaying();
        if (starting && track && isPlaying() && performance.now() > starting.since &&
            (track.key !== starting.previousKey || positionMs() < 5000)) {
            const started = starting;
            starting = null;
            current = { key: track.key, nearEnd: false };
            post({
                type: 'loaded', requestId: started.requestId, startMs: performance.now() - started.requested,
                title: track.title, artist: track.artist, album: track.album, artworkUrl: track.artworkUrl, durationMs: durationMs(),
            });
            postState();
            clearInterval(stateTimer);
            stateTimer = setInterval(postState, 1000);
            return;
        }
        if (!current) return;
        const duration = durationMs();
        if (duration > 0 && positionMs() > duration - 4000) current.nearEnd = true;
        // The track ended when the page moved on to another, or its audio finished.
        if ((track && track.key !== current.key) || event === 'ended' ||
            (current.nearEnd && !isPlaying() && positionMs() < 1000)) {
            finish('ended');
            return;
        }
        if (event !== 'durationchange') postState();
    };

    // Uses the page's own control when it has one, and the Web API only when it does not.
    const control = (action, details, fallback) => {
        if (!current) return;
        const handler = handlers[action];
        if (handler) {
            try {
                handler({ action, ...details });
                setTimeout(postState, 200);
                return;
            } catch {
                // Fall back to the Web API below.
            }
        }
        if (!deviceId) return;
        fallback().then(() => setTimeout(postState, 300)).catch((error) => post({ type: 'error', message: explain(error) }));
    };

    window.__riseSpotify = {
        async load(requestId, trackId) {
            const requested = performance.now();
            current = null;
            clearInterval(stateTimer);
            try {
                await whenReady();
                const previous = nowPlaying();
                starting = { requestId, requested, since: Infinity, previousKey: previous ? previous.key : '' };
                await api('PUT', onThisDevice('/me/player/play'), { uris: [`spotify:track:${trackId}`], position_ms: 0 });
                if (!starting || starting.requestId !== requestId) throw new Error('Another track was requested.');
                starting.since = performance.now();
                onPageChanged();
                const until = performance.now() + StartTimeoutMs;
                while (starting && starting.requestId === requestId && performance.now() < until) {
                    await delay(250);
                    onPageChanged();
                }
                if (starting && starting.requestId === requestId) {
                    starting = null;
                    throw new Error('Spotify took too long to start this track.');
                }
            } catch (error) {
                if (starting && starting.requestId === requestId) starting = null;
                post({ type: 'loadFailed', requestId, message: explain(error) });
            }
        },
        play: () => control('play', {}, () => api('PUT', onThisDevice('/me/player/play'))),
        pause: () => control('pause', {}, () => api('PUT', onThisDevice('/me/player/pause'))),
        seek: (ms) => {
            const target = Math.max(0, Math.round(ms));
            control('seekto', { seekTime: target / 1000, fastSeek: false },
                () => api('PUT', onThisDevice(`/me/player/seek?position_ms=${target}`)));
        },
        stop() {
            const playing = current || starting;
            starting = null;
            current = null;
            clearInterval(stateTimer);
            if (playing) pauseHere();
        },
        setVolume(value) {
            volume = value;
            applyVolume();
        },
    };
})();
