(function () {
    const storageKey = 'mf.snackbar.flash';
    const maxAgeMs = 15000;

    window.mfSnackbarFlash = {
        persist: function (severity, message, title) {
            try {
                const payload = {
                    severity: Number(severity),
                    message: String(message || ''),
                    title: title || null,
                    expiresAt: Date.now() + maxAgeMs
                };
                window.sessionStorage.setItem(storageKey, JSON.stringify(payload));
            } catch {
                // Ignore storage errors in restricted browser modes.
            }
        },
        consume: function () {
            try {
                const raw = window.sessionStorage.getItem(storageKey);
                window.sessionStorage.removeItem(storageKey);
                if (!raw) {
                    return null;
                }

                const parsed = JSON.parse(raw);
                if (!parsed || !parsed.message || Number(parsed.expiresAt || 0) < Date.now()) {
                    return null;
                }

                return {
                    severity: Number(parsed.severity || 0),
                    message: String(parsed.message),
                    title: parsed.title || null
                };
            } catch {
                return null;
            }
        }
    };
})();
