// Space selection persistence and clipboard helper for shared spaces.
//
// Owns the localStorage key so SpaceState.cs never has to know what it is
// called. Every storage call is guarded: private browsing and blocked storage
// throw on getItem/setItem, and falling back to Personal is always safe.
(function () {
    'use strict';

    var SPACE_KEY = 'billsManager.spaceId';

    function read() {
        try {
            var raw = window.localStorage.getItem(SPACE_KEY);
            if (!raw || !/^\d+$/.test(raw)) {
                return null;
            }

            var parsed = Number(raw);
            return Number.isSafeInteger(parsed) && parsed > 0 ? parsed : null;
        } catch (e) {
            return null;
        }
    }

    function write(id) {
        try {
            if (id === null || id === undefined) {
                window.localStorage.removeItem(SPACE_KEY);
            } else {
                window.localStorage.setItem(SPACE_KEY, String(id));
            }
        } catch (e) {
            // Private browsing or blocked storage; the selection still holds
            // for this circuit.
        }
    }

    async function copy(text) {
        try {
            if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
                await navigator.clipboard.writeText(String(text));
                return true;
            }
        } catch (e) {
            // Clipboard access denied or insecure context; caller falls back
            // to instructing the user to copy from the read-only input.
        }

        return false;
    }

    window.billsSpaces = { read: read, write: write, copy: copy };
})();
