window.mosnadPwa = (() => {
    let deferredInstallPrompt = null;

    window.addEventListener("beforeinstallprompt", (event) => {
        event.preventDefault();
        deferredInstallPrompt = event;
    });

    window.addEventListener("appinstalled", () => {
        deferredInstallPrompt = null;
    });

    if ("serviceWorker" in navigator) {
        window.addEventListener("load", () => {
            navigator.serviceWorker.register("/service-worker.js", { scope: "/" }).catch(() => {
                // Silent fallback: portal continues operating normally without SW.
            });
        });
    }

    return {
        canPromptInstall: () => deferredInstallPrompt !== null,
        promptInstall: async () => {
            if (!deferredInstallPrompt) {
                return false;
            }

            deferredInstallPrompt.prompt();
            const choice = await deferredInstallPrompt.userChoice;
            deferredInstallPrompt = null;
            return choice && choice.outcome === "accepted";
        }
    };
})();
