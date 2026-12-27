// Songs that fade in and out, and smart volume, as Apple Music's player has them (see apple/bridge.js). Both only change
// how loud the player is told to be, as its sound is out of reach.
//
// `player` has setVolume(share), isPlaying(), position() and duration() in seconds, and preview(item), which gives the
// address of a song's preview or ''. An item is anything with the song's `id`.
const createSound = (player) => {
    'use strict';

    // The listener's volume, the share of it that is heard while a song fades in or out, and how far smart volume turns
    // the song down.
    let volume = 1;
    let fade = 1;
    let songGain = 1;
    const applyVolume = () => player.setVolume(volume * fade * songGain);

    // The app's crossfade setting: a song fades in over its first seconds and out over its last. Only the player's
    // volume is used, so the two songs do not overlap. Stations are left alone: they may be live, with no end to fade to.
    const FadeStepMs = 50;
    let crossfadeSeconds = 0;
    let fades = false;
    let fadingIn = false;
    let fadeTimer = 0;

    const stopFading = () => {
        clearInterval(fadeTimer);
        fadeTimer = 0;
        fades = fadingIn = false;
        fade = 1;
    };

    // Works the fade out from the playhead alone, so pausing and seeking need nothing special. The timer only runs
    // while a fade is being heard.
    const updateFade = () => {
        let share = 1;
        if (fades && crossfadeSeconds > 0) {
            const position = player.position();
            const remaining = player.duration() - position;
            if (position >= crossfadeSeconds) fadingIn = false;
            if (fadingIn) share = position / crossfadeSeconds;
            if (player.duration() > 0) share = Math.min(share, remaining / crossfadeSeconds);
            share = Math.min(1, Math.max(0, share));
        }
        // Squared, because loudness is heard closer to that than to the plain volume.
        if (fade !== share * share) {
            fade = share * share;
            applyVolume();
        }
        const audible = share < 1 && player.isPlaying();
        if (audible && !fadeTimer) fadeTimer = setInterval(updateFade, FadeStepMs);
        if (!audible && fadeTimer) {
            clearInterval(fadeTimer);
            fadeTimer = 0;
        }
    };

    // Smart volume. Windows may play protected songs outside the browser's audio engine, so the page cannot hear them.
    // The service's preview of the song, a plain file, is measured instead, and the song is turned down by the player's
    // volume. That cannot go above what the listener chose, so quiet songs are left as they are.
    const TargetLufs = -14;
    const LargestCutDb = -15;
    const EaseMs = 1000;
    const PreviewTimeoutMs = 20000;
    const LoudnessKey = 'rise-preview-loudness';
    const MaxLoudnessKept = 1000;

    let smartVolume = false;
    // The song that is heard, or about to be.
    let levelled = null;
    let easeTimer = 0;
    // Each measured song's loudness in LUFS, by id. Read from storage when first needed.
    let loudness = null;
    const measuring = new Map();

    const setSongGain = (gain) => {
        clearInterval(easeTimer);
        songGain = gain;
        applyVolume();
    };

    // For a song that is already heard: a sudden step would stand out.
    const easeSongGain = (target) => {
        clearInterval(easeTimer);
        const from = songGain;
        const since = performance.now();
        easeTimer = setInterval(() => {
            const share = Math.min(1, (performance.now() - since) / EaseMs);
            songGain = from * (target / from) ** share;
            applyVolume();
            if (share === 1) clearInterval(easeTimer);
        }, FadeStepMs);
    };

    const gainFor = (lufs) => 10 ** (Math.min(0, Math.max(LargestCutDb, TargetLufs - lufs)) / 20);

    const knownLoudness = () => {
        if (!loudness) {
            try { loudness = new Map(JSON.parse(localStorage.getItem(LoudnessKey)) || []); } catch { loudness = new Map(); }
        }
        return loudness;
    };

    // A song measured before, or while the last one played, is at the right level from its first note. Another one starts
    // at the listener's volume, and is turned down once its preview has been measured.
    const levelSong = async (item) => {
        const id = item.id;
        levelled = item;
        const known = smartVolume ? knownLoudness().get(id) : undefined;
        setSongGain(known === undefined ? 1 : gainFor(known));
        if (!smartVolume || known !== undefined) return;
        const lufs = await measureSong(item);
        if (lufs !== null && smartVolume && levelled.id === id) easeSongGain(gainFor(lufs));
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

    const measurePreview = async (item) => {
        const url = await player.preview(item);
        if (!url) return null;
        const response = await fetch(url, { credentials: 'omit', priority: 'low', signal: AbortSignal.timeout(PreviewTimeoutMs) });
        if (!response.ok) return null;
        const audio = await new OfflineAudioContext(1, 1, MeterRate).decodeAudioData(await response.arrayBuffer());
        const lufs = integratedLoudness(audio);
        if (lufs === null) return null;
        const known = knownLoudness();
        known.set(item.id, Math.round(lufs * 100) / 100);
        if (known.size > MaxLoudnessKept) known.delete(known.keys().next().value);
        try { localStorage.setItem(LoudnessKey, JSON.stringify([...known])); } catch { /* Measured again after a restart. */ }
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

    return {
        apply: applyVolume,
        update: () => { if (crossfadeSeconds > 0) updateFade(); },
        stopFading,
        // Silent until the song has started, and faded in from there.
        beforeSong() {
            if (crossfadeSeconds > 0) fade = 0;
            applyVolume();
        },
        afterStart(canFade) {
            fades = canFade;
            fadingIn = fades && crossfadeSeconds > 0;
            updateFade();
        },
        // A song that was moved within is already being listened to, so it is not faded in any more.
        moved() { fadingIn = false; },
        level: levelSong,
        // Measures a song before it plays, when that is wanted.
        measure: (item) => (smartVolume ? measureSong(item) : Promise.resolve(null)),
        setVolume(value) {
            volume = value;
            applyVolume();
        },
        setSmartVolume(on) {
            if (on === smartVolume) return;
            smartVolume = on;
            if (levelled) levelSong(levelled);
        },
        // 0 turns the fades off, also for the song that is playing.
        setCrossfade(seconds) {
            crossfadeSeconds = seconds;
            updateFade();
        },
    };
};
