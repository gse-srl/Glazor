// Drives Popup.razor.js as a browser without closedby on <dialog> (Safari) runs it: the popup closes itself as its closedby
// asks, "any" on Esc and on a press outside, "closerequest" on Esc only, "none" never, and leaves no listener once closed.
// Of a popup and a list inside it, Esc closes the list first, and so does a press outside the list, in the popup or outside both.
// Usage: node PopupClosedByFallback.mjs <path to Popup.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";

globalThis.HTMLDialogElement = class { };   // no closedBy: the module falls back
globalThis.window = { innerWidth: 800, innerHeight: 600 };
const listeners = [];
globalThis.document = {
    addEventListener(type, fn) { listeners.push({ type, fn }); },
    removeEventListener(type, fn) {
        const i = listeners.findIndex(l => l.type === type && l.fn === fn);
        if (i >= 0)
            listeners.splice(i, 1);
    },
};
const { show } = await import(pathToFileURL(process.argv[2]).href);

const dispatch = (type, e) => { for (const l of listeners.filter(l => l.type === type)) l.fn(e); };
const inside = {}, outside = {};
// holds: what is inside the popup, a press target or a popup drawn in its content
const popup = (by, holds = [inside]) => {
    const onClose = [];
    return {
        open: false, offsetWidth: 10, offsetHeight: 10, style: {},
        show() { this.open = true; },
        close() {
            if (!this.open)
                return;
            this.open = false;
            for (const handler of [...onClose])
                handler();
        },
        getAttribute() { return by; },
        contains(target) { return target === this || holds.some(h => h === target || h.contains?.(target)); },
        addEventListener(type, fn, options) {
            if (type !== "close")
                return;
            const handler = options?.once ? () => { onClose.splice(onClose.indexOf(handler), 1); fn(); } : fn;
            onClose.push(handler);
        },
    };
};
const tryIt = by => {
    const p = popup(by);
    show(p);
    dispatch("keydown", { key: "Escape" });
    const escape = !p.open;
    p.close();
    show(p);
    dispatch("pointerdown", { target: outside });
    dispatch("pointerup", { target: outside });
    const pressOutside = !p.open;
    p.close();
    return { escape, pressOutside };
};

const single = { any: tryIt("any"), closerequest: tryIt("closerequest"), none: tryIt("none"), listenersLeft: listeners.length };

const state = (...popups) => popups.map(p => p.open ? "open" : "closed").join(",");
const inList = {}, inHost = {};
const list = popup("any", [inList]);
const host = popup("any", [inHost, list]);
show(host);
show(list);
dispatch("keydown", { key: "Escape" });
const firstEscape = state(host, list);
dispatch("keydown", { key: "Escape" });
const secondEscape = state(host, list);
show(host);
show(list);
dispatch("pointerdown", { target: inList });
dispatch("pointerup", { target: inList });
const pressInTheList = state(host, list);
dispatch("pointerdown", { target: inHost });
dispatch("pointerup", { target: inHost });
const pressInTheHost = state(host, list);
show(list);
dispatch("pointerdown", { target: outside });
dispatch("pointerup", { target: outside });
const pressOutsideBoth = state(host, list);
dispatch("pointerdown", { target: outside });
dispatch("pointerup", { target: outside });
const secondPressOutside = state(host, list);

console.log(JSON.stringify({ ...single, stacked: { firstEscape, secondEscape, pressInTheList, pressInTheHost, pressOutsideBoth, secondPressOutside, listenersLeft: listeners.length } }));
