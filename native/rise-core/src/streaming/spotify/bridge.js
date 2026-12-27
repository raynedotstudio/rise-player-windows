// Connects Spotify's own web player (open.spotify.com) to Rise Media Player. It takes far more memory than the player
// for other sites (see light.js), so it is only used when that one does not work.
// Injected before the page's scripts run. Spotify's player streams and decrypts the audio through the browser's
// licensed DRM module, exactly as it does in a browser tab; the app only sends commands and listens for state.
// Everything stays inside the page: a track is started with the play button of its own page, play, pause and seek go
// through the page's media controls (its Media Session handlers), and position, duration and the track's details are
// read from what the page reports to the browser. Spotify limits its Web API tightly, so that is only used when the
// page does not start a track. The page's button controls whichever device is playing, so playback is moved here first.
(() => {
    'use strict';
    if (window.top !== window || location.pathname === '/robots.txt' || window.__riseSpotify) return;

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
    // How long the page has to show a track, and to start it. Slow computers and connections need several seconds. The Web
    // API is asked after that.
    const PageTimeoutMs = 10000;
    // How long a page that was just opened has to show its controls.
    const OpenTimeoutMs = 20000;
    const PageStartTimeoutMs = 15000;
    // How long the button has to do something before it is pressed again: when it still offers to play, and when it says
    // that the track plays but nothing is heard.
    const PressAgainMs = 1500;
    const StuckMs = 5000;
    // How long a page that was just opened has to start its track by itself, and then to have the button say so.
    const OwnStartMs = 800;
    const OwnStartPressMs = 4000;
    const ReloadKey = 'riseReload';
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

    // What the page last told its player to play, by itself or for its button.
    let lastPlayCommand = '';
    const noteCommand = (url, body) => {
        if (url.includes('/player/command/') && typeof body === 'string' && body.includes('"endpoint":"play"')) lastPlayCommand = body;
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
            if (init && (init.method || '').toUpperCase() === 'POST') {
                noteDeviceRegistration(url, init.body);
                noteCommand(url, init.body);
            }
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

    // ---- Spotify Web API, with the page's own token: used only when the page itself cannot -------------------------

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
    // True while playback moves here from another device: its song comes along, and must not be heard.
    let isComingHere = false;
    const volumeProperty = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'volume');
    const applyVolume = () => {
        if (media) volumeProperty.set.call(media, isComingHere || isOldTrack() ? 0 : Math.min(1, Math.max(0, volume)));
    };
    const adopt = (element) => {
        // The short clip that repeats behind a song, not the song.
        if (element.loop) return;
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
    // When the page last reported something about its player.
    let changedAt = 0;
    // The id of the last track started, and the name the page gave it.
    let last = { trackId: '', key: '' };

    const postState = () => {
        // Between two songs the page has none, and what it says is not about this one.
        if (!current || current.isLeaving || (current.durationMs && !durationMs())) return;
        // Kept for when another device takes over, which clears them.
        current.positionMs = positionMs();
        current.durationMs = durationMs();
        post({ type: 'state', playing: isPlaying(), positionMs: current.positionMs, durationMs: current.durationMs });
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

    const trackPage = () => document.querySelector('[data-testid="track-page"]');
    const heading = () => {
        const title = trackPage() && trackPage().querySelector('h1');
        return title ? title.textContent.trim() : '';
    };

    // Once its button is pressed, the page carries on with the old track until the new one has loaded, however long that
    // takes. The two are only taken for the same track when the page opened has the old one's name, which can have more
    // after it ("- 2022 Remaster"). The audio can also start a moment before the page names the new track.
    const RenameTimeMs = 2000;
    const canBeSameTrack = () => {
        if (starting.isRepeat) return true;
        if (performance.now() <= starting.since + RenameTimeMs) return false;
        return !location.pathname.endsWith(`/track/${starting.trackId}`) || starting.previousKey.startsWith(heading());
    };
    const isSameTrackAgain = () => positionMs() < 5000 && canBeSameTrack();
    // The old track is not to be heard while the new one loads.
    const isOldTrack = () => {
        const track = starting && nowPlaying();
        return !!track && track.key === starting.previousKey && !canBeSameTrack();
    };

    // Another song in the middle of one: another device has taken over, which only pauses the song here. Taken for its end,
    // the next song would start and take playback back. The list of devices says so a moment later.
    const leaveOrEnd = async (left) => {
        if (left.isLeaving) return;
        left.isLeaving = true;
        await openDeviceList();
        const isElsewhere = await until(() => ownRow() || current !== left, 2000);
        if (current !== left) return;
        if (!isElsewhere) {
            finish('ended');
            return;
        }
        current = null;
        clearInterval(stateTimer);
        post({ type: 'state', playing: false, positionMs: left.positionMs, durationMs: left.durationMs });
    };

    // Called for every change the page reports. Decides when a requested track has started, and when it has ended.
    const onPageChanged = (event) => {
        changedAt = performance.now();
        const track = nowPlaying();
        if (starting && track && isPlaying() && performance.now() > starting.since &&
            (track.key !== starting.previousKey || isSameTrackAgain())) {
            const started = starting;
            started.isStarted = true;
            starting = null;
            applyVolume();
            current = { key: track.key, nearEnd: false, positionMs: 0, durationMs: durationMs() };
            last = { trackId: started.trackId, key: track.key };
            post({
                type: 'loaded', requestId: started.requestId, startMs: performance.now() - started.requested,
                title: track.title, artist: track.artist, album: track.album, artworkUrl: track.artworkUrl, durationMs: durationMs(),
            });
            postState();
            clearInterval(stateTimer);
            stateTimer = setInterval(postState, 1000);
            const now = current;
            // A track the page had part-way can carry on from there after all.
            setTimeout(() => {
                if (current !== now || !isPlaying()) return;
                if (playButton()) pauseLabel = labelOf(playButton());
                if (started.startAt > 0) seekInPage(started.startAt);
                else if (positionMs() > 4000) seekInPage(0);
            }, 1000);
            return;
        }
        if (!current) return;
        const duration = durationMs();
        if (duration > 0 && positionMs() > duration - 4000) current.nearEnd = true;
        if (!current.nearEnd && track && track.key !== current.key) {
            leaveOrEnd(current);
            return;
        }
        // The track ended when the page moved on to another, or its audio finished.
        if ((track && track.key !== current.key) || event === 'ended' ||
            (current.nearEnd && !isPlaying() && positionMs() < 1000)) {
            finish('ended');
            return;
        }
        if (event !== 'durationchange') postState();
    };

    const playButton = () => {
        const page = trackPage();
        return page && page.querySelector('[data-testid="action-bar-row"] [data-testid="play-button"]');
    };

    // The button's name while it would pause. Its language is the account's, so it is read once a track plays.
    let pauseLabel = 'Pause';
    const labelOf = (button) => button.getAttribute('aria-label') || '';

    const until = async (isDone, timeoutMs) => {
        const end = performance.now() + timeoutMs;
        while (!isDone()) {
            if (performance.now() >= end) return false;
            await delay(50);
        }
        return true;
    };

    // The page's list of devices, which it calls the device picker. It is left open: it shows at any time whether this
    // device is the one playing, and takes the place of the panel that plays clips behind the songs.
    // Its button is only named while another device plays, and is otherwise known by its place.
    const deviceButton = () => document.querySelector('[data-restore-focus-key="device_picker"]') ||
        document.querySelector('[data-testid="now-playing-bar"] span[role="presentation"] > button');
    const deviceList = () => document.querySelector('[data-testid="device-picker-row-sidepanel"]');
    // Listed as one to connect to, this device is not the one playing.
    const ownRow = () => document.querySelector(`[role="button"][aria-labelledby^="listrow-title-${CSS.escape(deviceId)} "]`);

    const openDeviceList = async () => {
        if (!await until(deviceButton, OpenTimeoutMs)) return false;
        // The panel is there a moment after the button is.
        if (!deviceList() && !await until(deviceList, 500) && deviceButton().getAttribute('aria-pressed') !== 'true') deviceButton().click();
        return await until(deviceList, PageTimeoutMs);
    };

    // Makes this the account's playing device. False when the page did not say that it is.
    const comeHere = async () => {
        if (!await openDeviceList()) return false;
        if (!ownRow()) return true;
        isComingHere = true;
        applyVolume();
        ownRow().click();
        if (!await until(() => !ownRow(), 5000)) return false;
        // The other device's song arrives a little later, and would replace one that was started before it.
        const since = performance.now();
        await until(() => performance.now() > Math.max(since + 1500, changedAt + 700), 5000);
        return true;
    };

    // Opens the track in the page and presses its play button. False when the page did not get that far.
    const pressPlay = async (trackId, isWanted) => {
        const path = `/track/${trackId}`;
        // While the track plays already, its button would pause it.
        if (isPlaying() && handlers.pause) {
            try { handlers.pause({ action: 'pause' }); } catch { }
            await until(() => !isPlaying(), 1000);
        }
        if (!location.pathname.endsWith(path)) {
            // The page moves between tracks without loading again. The button is that of the new track once its page has
            // taken the place of the old one, or has another name in it. Two tracks can have the same name, so it is not
            // waited for longer than a page needs.
            const old = trackPage();
            const oldHeading = heading();
            const before = nowPlaying();
            starting.previousKey = before ? before.key : '';
            // The page can start the track by itself.
            starting.since = performance.now();
            history.pushState({}, '', path);
            window.dispatchEvent(new PopStateEvent('popstate', { state: history.state }));
            if (old) await until(() => trackPage() !== old || heading() !== oldHeading || !isWanted(), PageTimeoutMs);
        }
        if (!await until(() => playButton() || !isWanted(), PageTimeoutMs) || !isWanted()) return false;
        const button = playButton();
        if (button.disabled || button.getAttribute('aria-disabled') === 'true') return false;
        isComingHere = false;
        applyVolume();
        // The first track page of a visit starts its track by itself. Its button would pause that, or start it a second
        // time, which leaves the page stuck.
        if (!media && await until(() => lastPlayCommand.includes(trackId) || !isWanted(), OwnStartMs)) {
            if (!isWanted()) return false;
            starting.startsItself = true;
            if (starting.since === Infinity) starting.since = performance.now();
            return true;
        }
        if (isPlaying()) return true;
        const before = nowPlaying();
        starting.previousKey = before ? before.key : '';
        starting.since = performance.now();
        applyVolume();
        button.click();
        return true;
    };

    // A page can say that a track plays when nothing does. It then ignores its button, and is loaded again. The new one carries on with the request.
    const reloadPage = () => {
        const { requestId, trackId, startAt } = starting;
        sessionStorage.setItem(ReloadKey, JSON.stringify({ requestId, trackId, startAt, volume }));
        location.reload();
        return new Promise(() => { });
    };

    // Waits for the track, and presses the button again when the page did nothing with it. A song brought back from the
    // last visit can take the track's place, and the page can take a track for playing that is not.
    const keepPressing = async (hasStarted) => {
        const end = performance.now() + PageStartTimeoutMs;
        let pressedAt = performance.now() + (starting.startsItself ? OwnStartPressMs - PressAgainMs : 0);
        while (!await hasStarted(200) && performance.now() < end) {
            const button = playButton();
            if (!button || isPlaying()) continue;
            const isStuck = labelOf(button) === pauseLabel;
            if (performance.now() - pressedAt < (isStuck ? StuckMs : PressAgainMs)) continue;
            if (isStuck && !starting.isReloaded) await reloadPage();
            button.click();
            pressedAt = performance.now();
        }
    };

    // A track that was paused part-way carries on from there; the app asked for it from its start. One that came from
    // another device is known by its name staying the same.
    const startOver = () => {
        const track = nowPlaying();
        if (!starting || starting.isStartedOver || !canBeSameTrack() || !track || track.key !== starting.previousKey || !isPlaying() || positionMs() < 5000) return;
        starting.isStartedOver = true;
        seekInPage(0);
    };

    // Moves the page's own seek bar. The page has no seek handler of its own for the browser to call.
    const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
    const seekInPage = (ms) => {
        const bar = document.querySelector('[data-testid="playback-progressbar"] input[type="range"]');
        if (!bar) return false;
        // Its steps are 5 seconds, for the keyboard.
        const step = bar.step;
        bar.step = '1';
        setValue.call(bar, String(ms));
        for (const name of ['input', 'change']) bar.dispatchEvent(new Event(name, { bubbles: true }));
        bar.step = step;
        return true;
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
        async load(requestId, trackId, startAt = 0, isReloaded = false) {
            const requested = performance.now();
            current = null;
            clearInterval(stateTimer);
            try {
                await whenReady();
                const previous = nowPlaying();
                const previousKey = previous ? previous.key : '';
                starting = { requestId, trackId, startAt, requested, since: Infinity, previousKey, isReloaded, startsItself: false, isRepeat: last.trackId === trackId && last.key === previousKey };
                const mine = starting;
                const isWanted = () => starting === mine;
                const hasStarted = (timeoutMs) => until(() => {
                    startOver();
                    onPageChanged();
                    return !isWanted();
                }, timeoutMs);
                if (await comeHere() && isWanted() && await pressPlay(trackId, isWanted)) {
                    await keepPressing(hasStarted);
                }
                if (mine.isStarted) return;
                if (!isWanted()) throw new Error('Another track was requested.');
                starting.since = Infinity;
                isComingHere = false;
                applyVolume();
                try {
                    await api('PUT', onThisDevice('/me/player/play'), { uris: [`spotify:track:${trackId}`], position_ms: 0 });
                } catch (error) {
                    // The limit is not why the track did not start; the page was.
                    throw error.status === 429 ? new Error('Spotify took too long to start this track.') : error;
                }
                if (!isWanted()) throw new Error('Another track was requested.');
                starting.since = performance.now();
                await hasStarted(StartTimeoutMs);
                if (mine.isStarted) return;
                if (isWanted()) {
                    starting = null;
                    throw new Error('Spotify took too long to start this track.');
                }
                throw new Error('Another track was requested.');
            } catch (error) {
                if (starting && starting.requestId === requestId) starting = null;
                applyVolume();
                post({ type: 'loadFailed', requestId, message: explain(error) });
            }
        },
        play: () => control('play', {}, () => api('PUT', onThisDevice('/me/player/play'))),
        pause: () => control('pause', {}, () => api('PUT', onThisDevice('/me/player/pause'))),
        seek: (ms) => {
            const target = Math.max(0, Math.round(ms));
            if (current && seekInPage(target)) {
                setTimeout(postState, 300);
                return;
            }
            control('seekto', { seekTime: target / 1000, fastSeek: false },
                () => api('PUT', onThisDevice(`/me/player/seek?position_ms=${target}`)));
        },
        stop() {
            const playing = current || starting;
            starting = null;
            current = null;
            clearInterval(stateTimer);
            if (playing) pauseHere();
            applyVolume();
        },
        setVolume(value) {
            volume = value;
            applyVolume();
        },
    };

    const reloaded = sessionStorage.getItem(ReloadKey);
    if (reloaded) {
        sessionStorage.removeItem(ReloadKey);
        const { requestId, trackId, startAt, volume: before } = JSON.parse(reloaded);
        volume = before;
        window.__riseSpotify.load(requestId, trackId, startAt, true);
    }
})();
