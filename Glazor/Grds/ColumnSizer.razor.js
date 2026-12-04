/*
 * Sizes a grid's column by the right border of its header cell: a span.glazor.col-sizer with data-glazor-sizer (the column's
 * name), placed directly in the cell. While the border is dragged .NET shows the column at the width the pointer asks for,
 * kept within the table: a call goes once the pointer has travelled a few pixels since the last one, one at a time, and the
 * latest position goes when it returns. Widths are measured from the cell as it was at the press, so that what .NET shows
 * does not feed back into what is asked. The release keeps what is shown; Esc, the pointer lost or a second finger put back
 * the size the drag started from.
 */

const THRESHOLD = 3;    // pixels the pointer moves before a press becomes a drag: a click sizes nothing
const STEP = 4;         // pixels the pointer travels between two calls, so a hand held still sends nothing
const MIN_WIDTH = 8;    // the narrowest the pointer can ask for

export function register(head, dotNetObjRef, enabled) {
    if (!head)   // removed by the render that passed it: the next render passes its replacement
        return;
    var sizer = head.$glazor$columnSizer;
    if (!sizer) {
        sizer = new ColumnSizer(head);
        head.$glazor$columnSizer = sizer;
    }
    sizer.reset(dotNetObjRef, enabled);
}

export function cleanup(head) {
    if (!head)   // a reference to an element removed from the DOM arrives as null
        return;
    var sizer = head.$glazor$columnSizer;
    if (sizer) {
        sizer.dispose();
        delete head.$glazor$columnSizer;
    }
}

function ColumnSizer(head) {
    var dotNet = null;
    var enabled = false;
    var press = null;   // { pointerId, x, name, left, width } from the press until it ends: the cell as it was then
    var drag = null;    // { x, sentX, pending } while dragging: the pointer, where it was sent from, the call in flight

    head.addEventListener("pointerdown", onDown);

    this.reset = function (dotNetObjRef, isEnabled) {
        dotNet = dotNetObjRef;
        enabled = isEnabled;
        if (!enabled)
            end(true);
    };

    this.dispose = function () {
        end(true);
        head.removeEventListener("pointerdown", onDown);
    };

    function onDown(evt) {
        if (!enabled || press || !evt.isPrimary || evt.button !== 0)
            return;
        var handle = evt.target instanceof Element ? evt.target.closest(".glazor.col-sizer") : null;
        var th = handle?.parentElement;
        if (!th || !head.contains(th) || !handle.dataset.glazorSizer)
            return;
        var rect = th.getBoundingClientRect();
        press = { pointerId: evt.pointerId, x: evt.clientX, name: handle.dataset.glazorSizer, left: rect.left, width: rect.width };
        window.addEventListener("pointerdown", onOtherDown, true);
        window.addEventListener("pointermove", onMove, true);
        window.addEventListener("pointerup", onUp, true);
        window.addEventListener("pointercancel", onCancel, true);
        window.addEventListener("keydown", onKey, true);
    }

    // A second finger is a gesture of its own, the two-finger scroll among them
    function onOtherDown(evt) {
        if (press && evt.pointerId !== press.pointerId)
            end(true);
    }

    function onMove(evt) {
        if (!press || evt.pointerId !== press.pointerId)
            return;
        if (!drag) {
            if (Math.abs(evt.clientX - press.x) < THRESHOLD)
                return;
            start();
        }
        evt.preventDefault();
        drag.x = evt.clientX;
        send();
    }

    function start() {
        drag = { x: press.x, sentX: press.x, pending: null };
        // The capture keeps hover effects, a clamper's popup for one, off the cells the drag crosses
        try {
            head.setPointerCapture(press.pointerId);
        } catch {
            // the pointer is gone: the next event ends the drag
        }
        head.classList.add("glazor-col-sizing");
        window.getSelection()?.removeAllRanges();
    }

    function send() {
        if (!drag || drag.pending || Math.abs(drag.x - drag.sentX) < STEP)
            return;
        var table = (head.closest("table") ?? head).getBoundingClientRect();
        var width = Math.max(MIN_WIDTH, Math.min(drag.x, table.right) - press.left);
        var current = drag;
        current.sentX = current.x;
        current.pending = dotNet.invokeMethodAsync("PreviewAsync", press.name, press.width, width)
            .catch(() => {
                // the circuit is gone: nothing to show
            })
            .finally(() => {
                current.pending = null;
                if (drag === current)
                    send();
            });
    }

    // After the call in flight, so .NET ends the drag on the size it last showed
    function finish(name, pending, method) {
        (pending ?? Promise.resolve())
            .then(() => dotNet.invokeMethodAsync(method, name))
            .catch(() => {
                // the circuit is gone
            });
    }

    function onUp(evt) {
        if (!press || evt.pointerId !== press.pointerId)
            return;
        if (!drag) {   // a click on the border: nothing to size
            end(false);
            return;
        }
        evt.preventDefault();
        var name = press.name, pending = drag.pending;
        end(false);
        swallowClick();
        finish(name, pending, "CommitAsync");
    }

    // The click that follows the release would reach the cell the pointer is over, its sort link among them
    function swallowClick() {
        var swallow = evt => {
            evt.stopPropagation();
            evt.preventDefault();
        };
        window.addEventListener("click", swallow, { capture: true, once: true });
        setTimeout(() => window.removeEventListener("click", swallow, true), 0);
    }

    function onCancel(evt) {
        if (press && evt.pointerId === press.pointerId)
            end(true);
    }

    // Esc ends the drag, and goes no further: a dialog around the grid would close
    function onKey(evt) {
        if (evt.key === "Escape" && drag) {
            evt.stopPropagation();
            evt.preventDefault();
            end(true);
        }
    }

    // cancel: the drag ends with no release, and .NET puts back the size it started from
    function end(cancel) {
        if (drag) {
            if (cancel)
                finish(press.name, drag.pending, "CancelAsync");
            head.classList.remove("glazor-col-sizing");
            drag = null;
        }
        if (press) {
            window.removeEventListener("pointerdown", onOtherDown, true);
            window.removeEventListener("pointermove", onMove, true);
            window.removeEventListener("pointerup", onUp, true);
            window.removeEventListener("pointercancel", onCancel, true);
            window.removeEventListener("keydown", onKey, true);
            press = null;
        }
    }
}
