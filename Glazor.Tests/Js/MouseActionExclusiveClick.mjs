// Drives MouseAction.razor.js against a fake element carrying an exclusive click stroke and a double-click stroke,
// with real timing: a slow double-click whose clicks are 300 ms apart, a single click, a click followed by another mouse
// event that a stroke handles, and clicks on two targets inside the element. Prints the callbacks as JSON.
// Usage: node MouseActionExclusiveClick.mjs <path to MouseAction.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";
const { registerMouseHandler, cleanup } = await import(pathToFileURL(process.argv[2]).href);

function El(tag, parent) {
    this.tagName = tag;
    this.parentElement = parent || null;
    const listeners = {};
    this.addEventListener = (type, fn) => { (listeners[type] ||= []).push(fn); };
    this.removeEventListener = (type, fn) => { listeners[type] = (listeners[type] || []).filter(f => f !== fn); };
    this.dispatch = (type, init) => {
        const evt = { type, target: this, srcElement: this, currentTarget: this, shiftKey: false, ctrlKey: false, clientX: 1, clientY: 2,
            stopPropagation() { }, preventDefault() { }, ...init };
        for (const fn of [...(listeners[type] || [])]) fn.call(this, evt);
    };
}

const sleep = ms => new Promise(r => setTimeout(r, ms));
const calls = [];
const td = new El("TD");
registerMouseHandler(new El("SPAN", td), { invokeMethodAsync: async () => { calls.push("click"); } }, "ProcessAsync", "click", false, false, true, "td", true, true);
registerMouseHandler(new El("SPAN", td), { invokeMethodAsync: async () => { calls.push("dblclick"); } }, "ProcessAsync", "dblclick", false, false, true, "td", true, false);

td.dispatch("click");
await sleep(300);
td.dispatch("click");
td.dispatch("dblclick");   // the browser sends it with the second click, within the OS interval
await sleep(700);
const slowDoubleClick = [...calls];
calls.length = 0;
td.dispatch("click");
await sleep(700);
const singleClick = [...calls];
calls.length = 0;

// A click held back, then another event of the same element before the window passes: only a double-click takes its place
const followed = {};
for (const [name, type, ctrlKey, init] of [["wheel", "wheel", false, { deltaY: 100 }], ["contextmenu", "contextmenu", false], ["ctrlClick", "click", true, { ctrlKey: true }]]) {
    registerMouseHandler(new El("SPAN", td), { invokeMethodAsync: async () => { calls.push(name); } }, "ProcessAsync", type, false, ctrlKey, true, "td", true, false);
    td.dispatch("click");
    await sleep(100);
    td.dispatch(type, init);
    await sleep(700);
    followed[name] = [...calls];
    calls.length = 0;
}

// Two targets inside the element, each clicked once within the window: the browser counts each click as a first one. Then a
// double-click on one and a click on the other
const clickSpan = new El("SPAN", td);
registerMouseHandler(clickSpan, { invokeMethodAsync: async (_, name, id) => { calls.push("click " + id); } }, "ProcessAsync", "click", false, false, true, "td", true, true);
const [a, b] = [{ id: "a" }, { id: "b" }];
td.dispatch("click", { target: a, detail: 1 });
await sleep(200);
td.dispatch("click", { target: b, detail: 1 });
await sleep(700);
const twoTargets = [...calls];
calls.length = 0;
td.dispatch("click", { target: a, detail: 1 });
td.dispatch("click", { target: a, detail: 2 });
td.dispatch("dblclick", { target: a, detail: 2 });
await sleep(200);
td.dispatch("click", { target: b, detail: 1 });
await sleep(700);
const afterDoubleClick = [...calls];
calls.length = 0;

// A click held back, then the component cleaned up, or disabled, before the window passes: nothing reaches .NET
td.dispatch("click");
cleanup(clickSpan, "td", "click", false, false);
await sleep(700);
const afterCleanup = [...calls];
calls.length = 0;
registerMouseHandler(clickSpan, { invokeMethodAsync: async () => { calls.push("click"); } }, "ProcessAsync", "click", false, false, true, "td", true, true);
td.dispatch("click");
registerMouseHandler(clickSpan, { invokeMethodAsync: async () => { calls.push("click"); } }, "ProcessAsync", "click", false, false, false, "td", true, true);
await sleep(700);
console.log(JSON.stringify({ slowDoubleClick, singleClick, followed, twoTargets, afterDoubleClick, afterCleanup, afterDisable: [...calls] }));
