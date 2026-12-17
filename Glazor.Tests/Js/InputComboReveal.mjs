// Drives InputCombo.razor.js with a fake list of ten options, 20 high each, in a list 60 high: the list scrolls just enough
// to show the option at the index, not at all for one already in view, and a call for an option or a list that is gone
// does nothing.
// Usage: node InputComboReveal.mjs <path to InputCombo.razor.js copied as .mjs>
import { pathToFileURL } from "node:url";

globalThis.document = { addEventListener() { } };   // the module binds the boxes' keys when it loads
const { reveal } = await import(pathToFileURL(process.argv[2]).href);

const list = {
    scrollTop: 0, clientHeight: 60,
    children: Array.from({ length: 10 }, (_, i) => ({ offsetTop: i * 20, offsetHeight: 20 })),
};
const at = index => {
    reveal(list, index);
    return list.scrollTop;
};

function attempt(call) {
    try {
        call();
        return "ok";
    } catch (e) {
        return `${e.constructor.name}: ${e.message}`;
    }
}

console.log(JSON.stringify({
    inView: at(2),
    below: at(5),
    stillInView: at(4),
    above: at(1),
    last: at(9),
    optionGone: attempt(() => reveal(list, 12)),
    listGone: attempt(() => reveal(null, 0)),
    afterGone: list.scrollTop,
}));
