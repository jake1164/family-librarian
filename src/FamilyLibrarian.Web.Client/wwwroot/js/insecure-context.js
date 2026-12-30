// Browsers hide crypto.subtle on plain-http origins other than localhost, and a home server is often reached that way.
// The .NET 11 loader refuses to start without it, although it only uses it for an optional startup cache key, so a
// digest that always fails is enough. Nothing is weakened: no hash is ever returned. This must load before
// blazor.webassembly.js. Remove it once the loader starts without crypto.subtle (dotnet/runtime issue 133695).
(() => {
    if (globalThis.crypto && !globalThis.crypto.subtle) {
        Object.defineProperty(globalThis.crypto, "subtle", {
            value: { digest: () => Promise.reject(new Error("crypto.subtle needs https")) }
        });
    }
})();
