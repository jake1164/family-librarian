// A suggestion only. iPad browsers can identify as a Mac; touch support distinguishes them from desktop Macs.
export function getPhonePlatform() {
    if (/Android/i.test(navigator.userAgent)) return "android";
    if (/iPhone|iPad|iPod/i.test(navigator.userAgent) ||
        (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1)) return "apple";
    return null;
}
