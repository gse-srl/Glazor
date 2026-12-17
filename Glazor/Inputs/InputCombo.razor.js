// The keys of every combo's box, taken by one listener on the document, installed when the module is first imported: a box
// registers nothing of its own, so a page of many combos costs each of them the import alone, and a key pressed as soon as
// a box has the focus is not lost while a handler would still be on its way. In the capture phase, so a key the box takes
// never reaches a handler around it: a dialog's Enter, the keys of a grid's row.
//   Enter, ArrowDown, ArrowUp: open the list, with a click on the box.
//   a character: opens the list too, and is kept with those typed while it opens; the search box takes them all when it
//   gets the focus, and tells the component with an input event.
// Space is the button's own click; Esc and Tab are left to the page.
const OPENING_MS = 3000;

function onKeyDown(evt) {
    if (evt.isComposing || evt.ctrlKey || evt.altKey || evt.metaKey)
        return;
    const box = evt.target?.closest?.('button.glazor.combo-button');
    if (box == null || box.disabled)
        return;
    const opens = evt.key === 'Enter' || evt.key === 'ArrowDown' || evt.key === 'ArrowUp';
    const typed = evt.key.length === 1 && evt.key !== ' ';
    if (!opens && !typed)
        return;
    evt.preventDefault();
    evt.stopPropagation();
    const combo = box.closest('.glazor.input-combo');
    if (combo == null)
        return;
    if (box.getAttribute('aria-expanded') === 'true')
        return;
    if (typed)
        combo.$glazor$typed = (combo.$glazor$typed ?? '') + evt.key;
    if (combo.$glazor$opening)
        return;
    // one click for the keys pressed while the list opens: a second would close it again
    combo.$glazor$opening = true;
    combo.$glazor$openingTimer = setTimeout(() => {
        combo.$glazor$opening = false;
        combo.$glazor$typed = undefined;   // the list did not open: what was typed for it is dropped
    }, OPENING_MS);
    box.click();
}

// The box's name as a screen reader takes it: its aria-label, its aria-labelledby or its labels, without what they hide
function boxName(box) {
    const label = box.getAttribute('aria-label');
    if (label)
        return label.trim();
    const ids = box.getAttribute('aria-labelledby');
    const sources = ids ? ids.split(/\s+/).map(id => document.getElementById(id)).filter(e => e != null) : [...(box.labels ?? [])];
    return sources.map(textOf).join(' ').trim();
}

function textOf(element) {
    const copy = element.cloneNode(true);
    for (const hidden of copy.querySelectorAll('[aria-hidden="true"]'))
        hidden.remove();
    return copy.textContent.replace(/\s+/g, ' ').trim();
}

function onFocusIn(evt) {
    const search = evt.target?.closest?.('input.glazor.combo-search');
    const combo = search?.closest('.glazor.input-combo');
    if (combo == null)
        return;
    // the focus leaves the box for the search box while the list is open: the search box, the list and their dialog take
    // the box's name, which a screen reader would otherwise no longer say
    const box = combo.querySelector('button.glazor.combo-button');
    const name = box == null ? '' : boxName(box);
    if (name) {
        search.$glazor$searchText ??= search.getAttribute('aria-label');
        search.setAttribute('aria-label', `${name}, ${search.$glazor$searchText}`);
        search.closest('dialog')?.setAttribute('aria-label', name);
        document.getElementById(search.getAttribute('aria-controls'))?.setAttribute('aria-label', name);
    }
    const typed = combo.$glazor$typed;
    clearTimeout(combo.$glazor$openingTimer);
    combo.$glazor$opening = false;
    combo.$glazor$typed = undefined;
    if (typed) {
        search.value = typed;
        search.dispatchEvent(new Event('input', { bubbles: true }));
    }
}

document.addEventListener('keydown', onKeyDown, true);
document.addEventListener('focusin', onFocusIn, true);

// Scrolls the list just enough to show its option at the index: up to its top when it is above what shows, down to its
// bottom when it is below. The options are the list's first children, and the list is their offset parent.
export function reveal(list, index) {
    const option = list?.children?.[index];
    if (option == null)   // taken out by a later render before this ran
        return;
    const top = option.offsetTop;
    const bottom = top + option.offsetHeight;
    if (top < list.scrollTop)
        list.scrollTop = top;
    else if (bottom > list.scrollTop + list.clientHeight)
        list.scrollTop = bottom - list.clientHeight;
}
