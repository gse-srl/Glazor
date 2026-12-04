// Drives ColumnSizer.razor.js against a fake table 500 px wide and 300 tall: column A at 100-200 with its border's handle at
// 195-200, column B at 200-300 with a label and no handle. .NET is a fake whose previews stay in flight until the probe lets
// them return. Prints as JSON, for each gesture, what reached .NET and what the page saw.
// Usage: node ColumnSizerDrag.mjs <path to ColumnSizer.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";

class FakeElement {
    constructor(tag, { classes = [], data = {}, left = 0, right = 0 } = {}) {
        this.tagName = tag.toUpperCase();
        this.parentElement = null;
        this.children = [];
        this.dataset = { ...data };
        this.style = {};
        this.listeners = {};
        this.rect = { left, right, top: 0, bottom: 40, width: right - left, height: 40 };
        const classSet = new Set(classes);
        this.classList = {
            add: c => classSet.add(c),
            remove: c => classSet.delete(c),
            contains: c => classSet.has(c),
        };
    }

    set className(value) {
        for (const c of value.split(" "))
            this.classList.add(c);
    }

    append(...kids) {
        for (const kid of kids) {
            kid.parentElement = this;
            this.children.push(kid);
        }
        return this;
    }

    appendChild(kid) {
        this.append(kid);
    }

    remove() {
        if (this.parentElement) {
            this.parentElement.children = this.parentElement.children.filter(k => k !== this);
            this.parentElement = null;
        }
    }

    // The selectors the script uses: a tag, classes and attributes, and lists of them
    matches(selector) {
        return selector.split(",").some(one => {
            const [, tag, classes, attrs] = one.trim().match(/^(\w*)((?:\.[\w-]+)*)((?:\[[\w-]+\])*)$/);
            if (tag && tag.toUpperCase() !== this.tagName)
                return false;
            if (classes.split(".").filter(Boolean).some(c => !this.classList.contains(c)))
                return false;
            return [...attrs.matchAll(/\[data-([\w-]+)\]/g)]
                .map(m => m[1].replace(/-(\w)/g, (_, c) => c.toUpperCase()))
                .every(key => this.dataset[key] !== undefined);
        });
    }

    closest(selector) {
        for (let e = this; e; e = e.parentElement) {
            if (e.matches(selector))
                return e;
        }
        return null;
    }

    contains(other) {
        for (let e = other; e; e = e.parentElement) {
            if (e === this)
                return true;
        }
        return false;
    }

    querySelectorAll(selector) {
        const found = [];
        const walk = e => {
            for (const kid of e.children) {
                if (kid.matches(selector))
                    found.push(kid);
                walk(kid);
            }
        };
        walk(this);
        return found;
    }

    getBoundingClientRect() {
        return this.rect;
    }

    addEventListener(type, fn) {
        (this.listeners[type] ||= []).push({ fn, once: false });
    }

    removeEventListener(type, fn) {
        this.listeners[type] = (this.listeners[type] || []).filter(l => l.fn !== fn);
    }

    setPointerCapture() {
    }
}

class FakeWindow extends FakeElement {
    addEventListener(type, fn, options) {
        (this.listeners[type] ||= []).push({ fn, once: options?.once === true });
    }

    getSelection() {
        return { removeAllRanges() { } };
    }
}

function fire(target, evt) {
    for (const listener of [...(target.listeners[evt.type] || [])]) {
        if (listener.once)
            target.removeEventListener(evt.type, listener.fn);
        listener.fn(evt);
    }
    return evt;
}

globalThis.Element = FakeElement;
globalThis.window = new FakeWindow("window");
globalThis.document = { body: new FakeElement("body"), createElement: tag => new FakeElement(tag) };
globalThis.MutationObserver = class {
    observe() {
    }

    disconnect() {
    }
};

const { register } = await import(pathToFileURL(process.argv[2]).href);

const table = new FakeElement("table", { left: 0, right: 500 });
table.rect = { left: 0, right: 500, top: 0, bottom: 300, width: 500, height: 300 };
const head = new FakeElement("thead", { left: 0, right: 500 });
const a = new FakeElement("th", { left: 100, right: 200 });
const b = new FakeElement("th", { left: 200, right: 300 });
const handle = new FakeElement("span", { classes: ["glazor", "col-sizer"], data: { glazorSizer: "A" }, left: 195, right: 200 });
const label = new FakeElement("a", { left: 210, right: 290 });
a.append(handle);
b.append(label);
table.append(head.append(new FakeElement("tr").append(a, b)));

let calls = [];
let inFlight = [];
const dotNet = {
    invokeMethodAsync: (name, ...args) => {
        calls.push([name, ...args].join(" "));
        if (name !== "PreviewAsync")
            return Promise.resolve();
        return new Promise(resolve => inFlight.push(resolve));
    },
};
register(head, dotNet, true);

function pointerEvent(type, target, x, id, kind) {
    return {
        type, target, clientX: x, clientY: 20, pointerId: id, isPrimary: id === 1, button: 0, pointerType: kind,
        stopped: false, prevented: false,
        stopPropagation() {
            this.stopped = true;
        },
        preventDefault() {
            this.prevented = true;
        },
    };
}

// A press goes through the window's capture listeners, then to the header it bubbles to; the rest the script takes on the window
function press(target, x, { id = 1, kind = "mouse" } = {}) {
    const evt = fire(window, pointerEvent("pointerdown", target, x, id, kind));
    fire(head, evt);
}

const move = (x, { id = 1, kind = "mouse" } = {}) => fire(window, pointerEvent("pointermove", head, x, id, kind));
const release = (x, { id = 1, kind = "mouse" } = {}) => fire(window, pointerEvent("pointerup", head, x, id, kind));
const clickSwallowed = target => fire(window, pointerEvent("click", target, 0, 1, "mouse")).stopped;
const sleep = ms => new Promise(r => setTimeout(r, ms));

// Lets the previews in flight return, and what they set going run
async function answer() {
    const resolves = inFlight;
    inFlight = [];
    resolves.forEach(r => r());
    await sleep(1);
}

async function gesture(run) {
    calls = [];
    const seen = (await run()) ?? {};
    await answer();
    await answer();
    await sleep(10);   // the swallowing listener goes on a timer of 0
    return { ...seen, calls, clean: !head.classList.contains("glazor-col-sizing") && inFlight.length === 0 };
}

const result = {};
result.click = await gesture(() => {
    press(handle, 198);
    move(199);
    release(199);
    return { swallowed: clickSwallowed(handle) };
});
result.small = await gesture(() => {
    press(handle, 198);
    move(201);
    release(201);
});
result.drag = await gesture(async () => {
    press(handle, 198);
    move(260);
    move(270);
    move(280);
    const whileInFlight = calls.length;
    await answer();
    move(282);
    const sizing = head.classList.contains("glazor-col-sizing");
    release(282);
    return { whileInFlight, sizing, swallowed: clickSwallowed(label) };
});
result.releaseInFlight = await gesture(async () => {
    press(handle, 198);
    move(260);
    release(300);
    await sleep(1);
    return { beforeAnswer: calls.length };
});
result.narrowest = await gesture(async () => {
    press(handle, 198);
    move(20);
    await answer();
    release(20);
});
result.widest = await gesture(async () => {
    press(handle, 198);
    move(700);
    await answer();
    release(700);
});
result.escape = await gesture(async () => {
    press(handle, 198);
    move(260);
    await answer();
    const key = fire(window, { type: "keydown", key: "Escape", ...pointerEvent("keydown", head, 0, 1, "mouse") });
    release(260);
    return { stopped: key.stopped, prevented: key.prevented };
});
result.secondPointer = await gesture(async () => {
    press(handle, 198, { kind: "touch" });
    move(260, { kind: "touch" });
    await answer();
    press(b, 250, { id: 2, kind: "touch" });
    move(280, { kind: "touch" });
    release(280, { kind: "touch" });
});
result.turnedOff = await gesture(async () => {
    press(handle, 198);
    move(260);
    await answer();
    register(head, dotNet, false);
    move(280);
    release(280);
    register(head, dotNet, true);
});
result.label = await gesture(() => {
    press(label, 250);
    move(300);
    release(300);
    return { swallowed: clickSwallowed(label) };
});
console.log(JSON.stringify(result));
