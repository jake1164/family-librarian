// Browsers offer navigator.clipboard only on https and localhost, and a home server is often reached over plain
// http. The older copy command works there, as long as it runs while the click is still being handled. That is why
// this is an ordinary script rather than a module imported on demand.
(() => {
    const copyBySelecting = (text) => {
        const focused = document.activeElement;
        const area = document.createElement("textarea");
        area.value = text;
        area.setAttribute("readonly", "");
        area.setAttribute("aria-hidden", "true");
        area.style.position = "fixed";
        area.style.top = "0";
        area.style.left = "0";
        area.style.opacity = "0";
        // Beside the button that was clicked, so a dialog that traps focus does not take the selection away.
        (focused?.parentElement ?? document.body).appendChild(area);
        try {
            area.focus({ preventScroll: true });
            area.select();
            area.setSelectionRange(0, text.length);
            return document.execCommand("copy");
        } catch {
            return false;
        } finally {
            area.remove();
            focused?.focus?.({ preventScroll: true });
        }
    };

    window.familyLibrarian = window.familyLibrarian || {};

    /** Resolves to true only if the browser reports that the text was copied. */
    window.familyLibrarian.copyText = (text) =>
        window.isSecureContext && navigator.clipboard
            ? navigator.clipboard.writeText(text).then(() => true, () => copyBySelecting(text))
            : Promise.resolve(copyBySelecting(text));
})();
