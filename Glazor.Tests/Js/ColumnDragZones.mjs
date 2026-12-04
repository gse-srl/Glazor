// Drives ColumnDrag.razor.js against a fake header 500 px wide: a fixed column at 0-100, three columns that move, A at 100-200,
// B at 200-300 and C at 300-400, each with its place, and the right arrow's room at 400-500. Column A holds a grip, a label,
// the handle that sizes it and a column menu. Prints as JSON, for each gesture, what reached .NET and what the page saw.
// Usage: node ColumnDragZones.mjs <path to ColumnDrag.razor.js copied as .mjs>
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

const head = new FakeElement("thead", { left: 0, right: 500 });
const fixed = new FakeElement("th", { left: 0, right: 100 });
const a = new FakeElement("th", { data: { glazorCol: "A", glazorColIdx: "1" }, left: 100, right: 200 });
const b = new FakeElement("th", { data: { glazorCol: "B", glazorColIdx: "2" }, left: 200, right: 300 });
const c = new FakeElement("th", { data: { glazorCol: "C", glazorColIdx: "3" }, left: 300, right: 400 });
const arrow = new FakeElement("th", { left: 400, right: 500 });
const grip = new FakeElement("span", { classes: ["glazor", "icon", "grip"], left: 100, right: 110 });
const label = new FakeElement("a", { left: 110, right: 200 });
const menuItem = new FakeElement("a", { left: 120, right: 190 });
const sizer = new FakeElement("span", { classes: ["glazor", "col-sizer"], data: { glazorSizer: "A" }, left: 195, right: 200 });
a.append(grip, label, sizer, new FakeElement("dialog").append(menuItem));
head.append(new FakeElement("tr").append(fixed, a, b, c, arrow));

let calls = [];
register(head, {
    invokeMethodAsync: async (name, ...args) => {
        calls.push([name, ...args].join(" "));
        return name === "Scroll" ? true : undefined;
    },
}, true);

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

async function gesture(run) {
    calls = [];
    const seen = (await run()) ?? {};
    await sleep(10);   // the swallowing listener goes on a timer of 0
    return {
        ...seen,
        calls,
        clean: document.body.children.length === 0 && !head.classList.contains("glazor-col-dragging")
            && head.querySelectorAll("th.glazor-col-dragged").length === 0,
    };
}

const result = {};
result.click = await gesture(() => {
    press(label, 150);
    move(152);
    release(152);
    return { swallowed: clickSwallowed(label) };
});
result.dropRightHalf = await gesture(() => {
    press(label, 150);
    move(280);
    const seen = {
        marker: document.body.children[0]?.style.left,
        dragging: head.classList.contains("glazor-col-dragging"),
        dragged: head.querySelectorAll("th.glazor-col-dragged").map(th => th.dataset.glazorCol),
    };
    release(280);
    return { ...seen, swallowed: clickSwallowed(label) };
});
result.dropLeftHalf = await gesture(() => {
    press(label, 150);
    move(210);
    const marker = document.body.children[0]?.style.left;
    release(210);
    return { marker };
});
result.scrollLeft = await gesture(async () => {
    press(c, 350);
    move(50);
    await sleep(450);
    release(50);
});
result.scrollRight = await gesture(async () => {
    press(label, 150);
    move(450);
    await sleep(450);
    release(450);
});
result.escape = await gesture(() => {
    press(label, 150);
    move(280);
    const key = fire(window, { type: "keydown", key: "Escape", ...pointerEvent("keydown", head, 0, 1, "mouse") });
    release(280);
    return { stopped: key.stopped, prevented: key.prevented };
});
result.touchLabel = await gesture(() => {
    press(label, 150, { kind: "touch" });
    move(280, { kind: "touch" });
    release(280, { kind: "touch" });
});
result.touchGrip = await gesture(() => {
    press(grip, 105, { kind: "touch" });
    move(280, { kind: "touch" });
    release(280, { kind: "touch" });
});
result.secondPointer = await gesture(() => {
    press(label, 150);
    press(b, 250, { id: 2 });
    move(280);
    release(280);
});
result.menu = await gesture(() => {
    press(menuItem, 150);
    move(170);
    release(170);
    return { swallowed: clickSwallowed(menuItem) };
});
result.sizer = await gesture(() => {
    press(sizer, 198);
    move(280);
    release(280);
});
console.log(JSON.stringify(result));
