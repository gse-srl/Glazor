// Drives InputAmount.razor.js through a fake document: at the numeric keypad's decimal key the module's one listener writes
// the decimal separator the input carries, as if typed, and leaves every other key and every other input alone.
// Usage: node InputAmountKeypad.mjs <path to InputAmount.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";

let listener = null;
let inserted = [];
let insertTextWorks = true;
globalThis.document = {
    addEventListener(type, handler) { if (type === "keydown") listener = handler; },
    execCommand(command, ui, text) {
        if (!insertTextWorks)
            return false;
        inserted.push(`${command}:${text}`);
        return true;
    },
};
globalThis.Event = class { constructor(type) { this.type = type; } };
await import(pathToFileURL(process.argv[2]).href);

function input(separator, extra = {}) {
    return {
        value: "12", selectionStart: 2, selectionEnd: 2, events: [], ...extra,
        getAttribute: name => name === "data-glazor-decimal" ? separator : null,
        setRangeText(text, start, end) { this.value = this.value.slice(0, start) + text + this.value.slice(end); },
        dispatchEvent(evt) { this.events.push(evt.type); },
    };
}

function press(target, key, code, modifiers = {}) {
    inserted = [];
    const evt = { key, code, target, prevented: false, preventDefault() { this.prevented = true; }, ...modifiers };
    listener(evt);
    return { prevented: evt.prevented, inserted: inserted.join(), value: target.value, events: target.events };
}

const comma = input(",");
const result = {
    keypadPoint: press(comma, ".", "NumpadDecimal"),
    mainPoint: press(comma, ".", "Period"),
    numLockOff: press(comma, "Delete", "NumpadDecimal"),
    withCtrl: press(comma, ".", "NumpadDecimal", { ctrlKey: true }),
    separatorIsThePoint: press(input(null), ".", "NumpadDecimal"),
    keypadAlreadyComma: press(comma, ",", "NumpadDecimal"),
    readOnly: press(input(",", { readOnly: true }), ".", "NumpadDecimal"),
    notAnInput: press({ }, ".", "NumpadDecimal"),
};
insertTextWorks = false;
result.withoutInsertText = press(input(","), ".", "NumpadDecimal");
console.log(JSON.stringify(result));
