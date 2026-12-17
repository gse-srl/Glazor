// Drives Popup.razor.js through fake dialogs: showing a popup closes those open beside it and leaves open the ones it is
// inside, a popup that closes takes those inside it along, and a popup shown at a point that would cross the right or bottom
// edge of the viewport opens to the left of, or above, the point.
// Usage: node PopupShow.mjs <path to Popup.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";

globalThis.HTMLDialogElement = class { };
HTMLDialogElement.prototype.closedBy = "any";   // the browser does closedby itself
globalThis.window = { innerWidth: 800, innerHeight: 600 };
const { show, close } = await import(pathToFileURL(process.argv[2]).href);

// inside: the popups drawn in this one's content
const popup = (name, width = 100, height = 50, inside = []) => {
    const onClose = [];
    return {
        name, open: false, closes: 0, offsetWidth: width, offsetHeight: height, style: { left: "", top: "", positionArea: "" },
        show() { this.open = true; },
        close() {
            if (!this.open)
                return;
            this.open = false;
            this.closes++;
            for (const handler of [...onClose])
                handler();
        },
        getAttribute() { return "any"; },
        contains(other) { return other === this || inside.some(p => p.contains(other)); },
        addEventListener(type, fn) { if (type === "close") onClose.push(fn); },
    };
};

const first = popup("first"), second = popup("second");
show(first);
show(second);
show(second);   // shown again: the one open is itself
const besideEachOther = { first: { open: first.open, closes: first.closes }, second: { open: second.open, closes: second.closes } };
const placed = (p, x, y) => { show(p, x, y); return `${p.style.left},${p.style.top}`; };

// shown at a point twice, then without one: the corner and the anchor's area the Style gave it come back
const both = popup("both"), fixedByStyle = popup("fixedByStyle");
both.style.positionArea = "bottom span-right";
fixedByStyle.style.left = "5px";
const pointThenStyle = p => {
    show(p, 50, 40);
    const areaAtThePoint = p.style.positionArea;
    show(p, 60, 45);
    show(p);
    return `${p.style.left},${p.style.top},${areaAtThePoint}->${p.style.positionArea}`;
};

// a list in a popup: shown over it, closed by another list of the same popup, and closed with it
const state = (...popups) => popups.map(p => p.open ? "open" : "closed").join(",");
const list = popup("list"), otherList = popup("otherList");
const host = popup("host", 100, 50, [list, otherList]);
const beside = popup("beside");
show(host);
show(list);
const listOverItsHost = state(host, list);
show(otherList);
const otherListOfTheHost = state(host, list, otherList);
show(beside);
const popupBeside = state(host, otherList, beside);
show(host);
show(list);
close(host);
const hostClosedByCode = state(host, list);
show(host);
show(list);
host.close();   // as the browser closes it, on Esc or a press outside
const hostClosedByTheBrowser = state(host, list);
show(list);     // the list alone is open now: the popup beside closes it, as ever
show(beside);
const afterItsHostClosed = state(list, beside);

console.log(JSON.stringify({
    listOverItsHost, otherListOfTheHost, popupBeside, hostClosedByCode, hostClosedByTheBrowser, afterItsHostClosed,
    ...besideEachOther,
    inside: placed(popup("inside"), 50, 40),
    rightEdge: placed(popup("rightEdge"), 750, 20),
    bottomEdge: placed(popup("bottomEdge"), 10, 580),
    tallerThanTheViewport: placed(popup("tall", 100, 700), 30, 590),
    anchoredAfterAPoint: pointThenStyle(both),
    styleCornerAfterAPoint: pointThenStyle(fixedByStyle),
    pointAgain: placed(both, 70, 50),
}));
