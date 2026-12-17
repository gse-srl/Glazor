// The decimal key of the numeric keypad types a point whatever the keyboard's language, so where the decimal separator is
// a comma an amount typed on the keypad would not be read. One listener on the document, installed when the module is
// first imported, writes the separator instead in every amount input: each carries it in data-glazor-decimal, and an input
// whose separator is the point carries none.
function onKeyDown(evt) {
    // with NumLock off the same key is Delete
    if (evt.code !== 'NumpadDecimal' || evt.key.length !== 1 || evt.isComposing || evt.ctrlKey || evt.altKey || evt.metaKey)
        return;
    const input = evt.target;
    const separator = input?.getAttribute?.('data-glazor-decimal');
    if (!separator || evt.key === separator || input.readOnly || input.disabled)
        return;
    evt.preventDefault();
    // as if typed: it replaces the selection, the field's undo keeps it and leaving the field fires change
    if (!document.execCommand?.('insertText', false, separator)) {
        input.setRangeText(separator, input.selectionStart ?? input.value.length, input.selectionEnd ?? input.value.length, 'end');
        input.dispatchEvent(new Event('input', { bubbles: true }));
    }
}

document.addEventListener('keydown', onKeyDown, true);
