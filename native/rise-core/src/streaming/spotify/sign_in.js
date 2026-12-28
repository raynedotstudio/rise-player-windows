// Notes what Spotify's page signs its own requests with, and the plan it is told the account has.
(() => {
    if (window.__riseSpotifyAuth) return;
    const auth = window.__riseSpotifyAuth = { bearer: '', clientToken: '', product: '' };
    const noteHeader = (name, value) => {
        const key = String(name).toLowerCase();
        const text = String(value || '').trim();
        if (key === 'authorization' && /^bearer ./i.test(text)) auth.bearer = text.slice(7).trim();
        else if (key === 'client-token' && text) auth.clientToken = text;
    };
    const noteHeaders = (headers) => {
        try {
            if (headers) new Headers(headers).forEach((value, name) => noteHeader(name, value));
        } catch {}
    };
    const readProduct = (url, data) => {
        if (!data || typeof data !== 'object') return '';
        const account = data.data && data.data.me && data.data.me.account;
        if (account && typeof account.product === 'string') return account.product;
        if (url.includes('product_state') && typeof data.type === 'string') return data.type;
        if (/\/v1\/me(\?|$)/.test(url) && typeof data.product === 'string') return data.product;
        return '';
    };
    const noteProduct = (url, response) => {
        if (!/pathfinder|product_state|\/v1\/me(\?|$)/.test(url) || !response.ok) return;
        response.clone().json().then((data) => {
            const product = readProduct(url, data);
            if (product) auth.product = product;
        }).catch(() => {});
    };
    const isSpotify = (url) => {
        try {
            return new URL(url, location.href).hostname.endsWith('.spotify.com');
        } catch {
            return false;
        }
    };

    const pageFetch = window.fetch;
    window.fetch = function (input, init) {
        const url = input instanceof Request ? input.url : String(input);
        const result = pageFetch.apply(this, arguments);
        if (isSpotify(url)) {
            if (input instanceof Request) noteHeaders(input.headers);
            noteHeaders(init && init.headers);
            result.then((response) => noteProduct(url, response)).catch(() => {});
        }
        return result;
    };
    const { open, setRequestHeader } = XMLHttpRequest.prototype;
    XMLHttpRequest.prototype.open = function (method, url) {
        this.__riseIsSpotify = isSpotify(url);
        return open.apply(this, arguments);
    };
    XMLHttpRequest.prototype.setRequestHeader = function (name, value) {
        if (this.__riseIsSpotify) noteHeader(name, value);
        return setRequestHeader.apply(this, arguments);
    };
})();
