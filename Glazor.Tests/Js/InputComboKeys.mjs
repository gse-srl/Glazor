// Drives InputCombo.razor.js through a fake document: the module's one listener takes the keys of a combo's box, opens the
// list with one click however many keys are pressed while it opens, and hands the characters typed to the search box when
// that gets the focus, with the box's name for the search box, the list and their dialog. Timers are the probe's own, so
// the wait for a list that never opens is run by hand.
// Usage: node InputComboKeys.mjs <path to InputCombo.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";

const listeners = {};
const timers = [];
globalThis.document = { addEventListener(type, listener) { listeners[type] = listener; } };
globalThis.Event = class { constructor(type) { this.type = type; } };
globalThis.setTimeout = callback => timers.push(callback);
globalThis.clearTimeout = id => { if (id) timers[id - 1] = null; };
await import(pathToFileURL(process.argv[2]).href);

function combo(disabled = false) {
    const self = { clicks: 0, expanded: "false" };
    self.box = {
        disabled,
        click() { self.clicks++; },
        getAttribute: name => name === "aria-expanded" ? self.expanded : null,
        closest: selector => selector.startsWith("button") ? self.box : selector === ".glazor.input-combo" ? self : null,
    };
    self.search = {
        value: "", events: [],
        dispatchEvent(evt) { this.events.push(evt.type); },
        closest: selector => selector.startsWith("input") ? self.search : selector === ".glazor.input-combo" ? self : null,
    };
    self.querySelector = () => null;   // a box with no name, but in the naming scenario
    return self;
}

// An element that keeps the attributes set on it
function element(attributes = {}) {
    return {
        attributes,
        getAttribute(name) { return this.attributes[name] ?? null; },
        setAttribute(name, value) { this.attributes[name] = value; },
    };
}

function key(target, name, modifiers = {}) {
    const evt = {
        key: name, target, prevented: false, stopped: false, ...modifiers,
        preventDefault() { this.prevented = true; },
        stopPropagation() { this.stopped = true; },
    };
    listeners.keydown(evt);
    return evt.prevented && evt.stopped ? "taken" : evt.prevented || evt.stopped ? "half" : "left";
}
const focusSearch = c => listeners.focusin({ target: c.search });

const enter = combo();
const enterKey = key(enter.box, "Enter");
const arrow = combo();
const arrowKeys = [key(arrow.box, "ArrowDown"), key(arrow.box, "ArrowUp")];

const typing = combo();
const typedKeys = ["i", "t", "a"].map(k => key(typing.box, k));
focusSearch(typing);
focusSearch(typing);   // the focus back in the search box later: nothing typed is waiting

const never = combo();
key(never.box, "x");
timers.filter(t => t).forEach(t => t());   // the list did not open in time
focusSearch(never);

const open = combo();
open.expanded = "true";
const openKey = key(open.box, "z");
focusSearch(open);

// a box named by its label, whose required mark is hidden from a screen reader
const named = combo();
const label = {
    cloneNode() {
        const copy = { textContent: "Album\n  *" };
        copy.querySelectorAll = selector => selector === '[aria-hidden="true"]' ? [{ remove() { copy.textContent = "Album\n  "; } }] : [];
        return copy;
    },
};
Object.assign(named.box, element(), { labels: [label] });
named.querySelector = selector => selector === "button.glazor.combo-button" ? named.box : null;
const dialog = element();
const list = element();
Object.assign(named.search, element({ "aria-label": "Search", "aria-controls": "list-1" }));
const searchClosest = named.search.closest;
named.search.closest = selector => selector === "dialog" ? dialog : searchClosest(selector);
globalThis.document.getElementById = id => id === "list-1" ? list : null;
focusSearch(named);
focusSearch(named);   // the focus back in the search box: the name is not said twice

const disabled = combo(true);
const elsewhere = { closest: () => null };

console.log(JSON.stringify({
    enter: { key: enterKey, clicks: enter.clicks },
    arrows: { keys: arrowKeys, clicks: arrow.clicks },
    typing: { keys: typedKeys, clicks: typing.clicks, search: typing.search.value, events: typing.search.events },
    neverOpened: { clicks: never.clicks, search: never.search.value, events: never.search.events },
    alreadyOpen: { key: openKey, clicks: open.clicks, search: open.search.value },
    named: { search: named.search.getAttribute("aria-label"), dialog: dialog.getAttribute("aria-label"), list: list.getAttribute("aria-label") },
    left: {
        escape: key(enter.box, "Escape"), tab: key(enter.box, "Tab"), space: key(enter.box, " "),
        ctrl: key(enter.box, "a", { ctrlKey: true }), composing: key(enter.box, "a", { isComposing: true }),
        disabled: key(disabled.box, "Enter"), elsewhere: key(elsewhere, "Enter"),
    },
    disabledClicks: disabled.clicks,
}));
