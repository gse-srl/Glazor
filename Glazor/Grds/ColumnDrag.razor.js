/*
 * Drags a grid's column by its header cell: with a mouse anywhere on it but the border that sizes it, with a touch only by its grip, so that a pan can
 * start on the rest of the header. A cell with data-glazor-col (the column's name) and data-glazor-col-idx (its
 * place among the columns to show) can be dragged and dropped on. Left of the first such cell in view, over the fixed columns
 * and the left arrow, a drag scrolls the columns left; right of the last, over the right arrow, it scrolls them right; a drop
 * there goes at that end of the columns in view. Places are read from positions, not from the cell under the pointer: the
 * cells change width as a scroll step changes the columns shown. Everything during the drag stays here, the drop marker and
 * the scroll steps' timer; .NET is called once per scroll step and once for the drop.
 */

const THRESHOLD = 5;    // pixels the pointer moves before a press becomes a drag, so a click still sorts
const SCROLL_MS = 400;  // between two scroll steps while a drag hovers an arrow

export function register(head, dotNetObjRef, enabled) {
    if (!head)   // removed by the render that passed it: the next render passes its replacement
        return;
    var drag = head.$glazor$columnDrag;
    if (!drag) {
        drag = new ColumnDrag(head);
        head.$glazor$columnDrag = drag;
    }
    drag.reset(dotNetObjRef, enabled);
}

export function cleanup(head) {
    if (!head)   // a reference to an element removed from the DOM arrives as null
        return;
    var drag = head.$glazor$columnDrag;
    if (drag) {
        drag.dispose();
        delete head.$glazor$columnDrag;
    }
}

function ColumnDrag(head) {
    var dotNet = null;
    var enabled = false;
    var press = null;   // { pointerId, x, y, name } from the press until it becomes a drag or ends
    var drag = null;    // { name, x, y, insertIdx, dir, timer, marker, observer } while dragging

    head.addEventListener("pointerdown", onDown);
    head.addEventListener("dragstart", onNativeDragStart);

    this.reset = function (dotNetObjRef, isEnabled) {
        dotNet = dotNetObjRef;
        enabled = isEnabled;
        if (!enabled)
            end();
    };

    this.dispose = function () {
        end();
        head.removeEventListener("pointerdown", onDown);
        head.removeEventListener("dragstart", onNativeDragStart);
    };

    // The sort link is a link: the browser's own drag of it would carry its URL
    function onNativeDragStart(evt) {
        if (enabled && evt.target instanceof Element && evt.target.closest("th[data-glazor-col]"))
            evt.preventDefault();
    }

    function onDown(evt) {
        if (!enabled || press || drag || !evt.isPrimary || evt.button !== 0)
            return;
        var th = evt.target instanceof Element ? evt.target.closest("th[data-glazor-col]") : null;
        if (!th || !head.contains(th) || evt.target.closest("input, select, textarea"))
            return;
        if (evt.target.closest(".glazor.col-sizer"))   // the border sizes the column
            return;
        var dialog = evt.target.closest("dialog");   // the column menu is rendered inside the cell
        if (dialog && th.contains(dialog))
            return;
        if (evt.pointerType === "touch" && !evt.target.closest(".glazor.icon.grip"))
            return;
        press = { pointerId: evt.pointerId, x: evt.clientX, y: evt.clientY, name: th.dataset.glazorCol };
        window.addEventListener("pointerdown", onOtherDown, true);
        window.addEventListener("pointermove", onMove, true);
        window.addEventListener("pointerup", onUp, true);
        window.addEventListener("pointercancel", onCancel, true);
        window.addEventListener("keydown", onKey, true);
    }

    // A second finger is a gesture of its own, the two-finger scroll among them
    function onOtherDown(evt) {
        if (press && evt.pointerId !== press.pointerId)
            end();
    }

    function onMove(evt) {
        if (!press || evt.pointerId !== press.pointerId)
            return;
        if (!drag) {
            if (Math.abs(evt.clientX - press.x) < THRESHOLD && Math.abs(evt.clientY - press.y) < THRESHOLD)
                return;
            start();
        }
        evt.preventDefault();
        drag.x = evt.clientX;
        drag.y = evt.clientY;
        track(true);
    }

    function start() {
        var marker = document.createElement("div");
        marker.className = "glazor col-drop-marker";
        marker.style.display = "none";
        (head.closest("dialog") ?? document.body).appendChild(marker);   // inside a modal dialog, above it with it
        drag = { name: press.name, x: press.x, y: press.y, insertIdx: null, dir: 0, timer: null, marker: marker, observer: null };
        // The capture keeps hover effects, a clamper's popup for one, off the cells the drag crosses
        try {
            head.setPointerCapture(press.pointerId);
        } catch {
            // the pointer is gone: the next event ends the drag
        }
        head.classList.add("glazor-col-dragging");
        window.getSelection()?.removeAllRanges();
        // A scroll step re-renders the header: the place under the pointer and the cell dragged are found again
        drag.observer = new MutationObserver(() => {
            if (drag)
                track(false);
        });
        drag.observer.observe(head, { childList: true, subtree: true, attributes: true, attributeFilter: ["data-glazor-col", "data-glazor-col-idx"] });
    }

    // moved: the pointer moved; otherwise a render changed the header under a pointer that stands still
    function track(moved) {
        var dir = 0, insertIdx = null, at = null;
        var cells = [...head.querySelectorAll("th[data-glazor-col-idx]")];
        var box = head.getBoundingClientRect();
        if (!moved && drag.dir !== 0) {
            // A scroll step: the columns changed width and the zone under the pointer with them, so it scrolls on until the
            // pointer moves, at that end of the columns in view
            dir = drag.dir;
            if (cells.length > 0) {
                var end = edgeCell(cells, dir), endRect = end.getBoundingClientRect();
                insertIdx = Number(end.dataset.glazorColIdx) + (dir > 0 ? 1 : 0);
                at = dir > 0 ? endRect.right : endRect.left;
            }
        }
        else if (cells.length > 0 && drag.x >= box.left && drag.x <= box.right && drag.y >= box.top && drag.y <= box.bottom) {
            var first = edgeCell(cells, -1), last = edgeCell(cells, 1);
            var firstRect = first.getBoundingClientRect(), lastRect = last.getBoundingClientRect();
            if (drag.x < firstRect.left) {
                dir = -1;
                insertIdx = Number(first.dataset.glazorColIdx);
                at = firstRect.left;
            }
            else if (drag.x > lastRect.right) {
                dir = 1;
                insertIdx = Number(last.dataset.glazorColIdx) + 1;
                at = lastRect.right;
            }
            else {
                // Across, not under: a group's header above its columns is over the column below it
                var over = cells.find(th => {
                    var r = th.getBoundingClientRect();
                    return drag.x >= r.left && drag.x <= r.right;
                });
                if (over) {
                    var rect = over.getBoundingClientRect();
                    var after = drag.x > rect.left + rect.width / 2;
                    insertIdx = Number(over.dataset.glazorColIdx) + (after ? 1 : 0);
                    at = after ? rect.right : rect.left;
                }
            }
        }
        drag.insertIdx = insertIdx;
        showMarker(at);
        markDragged();
        scrollWhileOver(dir);
    }

    // The column in view with the lowest place, or the highest
    function edgeCell(cells, dir) {
        return cells.reduce((a, b) => (Number(b.dataset.glazorColIdx) - Number(a.dataset.glazorColIdx)) * dir > 0 ? b : a);
    }

    function showMarker(at) {
        if (at === null) {
            drag.marker.style.display = "none";
            return;
        }
        var rect = head.getBoundingClientRect();
        drag.marker.style.display = "block";
        drag.marker.style.left = "0px";
        drag.marker.style.top = "0px";
        // A dialog with a transform is the containing block of a fixed element: the place is taken from the marker's own origin
        var origin = drag.marker.getBoundingClientRect();
        drag.marker.style.left = (at - 1 - origin.left) + "px";
        drag.marker.style.top = (rect.top - origin.top) + "px";
        drag.marker.style.height = rect.height + "px";
    }

    // Found by name each time: a render after a scroll step may give the cell to another column
    function markDragged() {
        head.querySelectorAll("th.glazor-col-dragged").forEach(th => th.classList.remove("glazor-col-dragged"));
        head.querySelectorAll("th[data-glazor-col]").forEach(th => {
            if (th.dataset.glazorCol === drag.name)
                th.classList.add("glazor-col-dragged");
        });
    }

    function scrollWhileOver(dir) {
        if (dir === drag.dir)
            return;
        clearInterval(drag.timer);
        drag.timer = null;
        drag.dir = dir;
        if (dir !== 0)
            drag.timer = setInterval(step, SCROLL_MS);
    }

    async function step() {
        if (!drag || drag.stepping || drag.dir === 0)
            return;
        drag.stepping = true;
        try {
            var more = await dotNet.invokeMethodAsync("Scroll", drag.dir);
            if (drag && !more) {
                clearInterval(drag.timer);   // at the end: dir stays, so hovering on does not restart it
                drag.timer = null;
            }
        }
        catch {
            end();   // the circuit is gone
        }
        finally {
            if (drag)
                drag.stepping = false;
        }
    }

    function onUp(evt) {
        if (!press || evt.pointerId !== press.pointerId)
            return;
        if (!drag) {   // a click: left to the cell
            end();
            return;
        }
        evt.preventDefault();
        var name = drag.name, insertIdx = drag.insertIdx;
        end();
        swallowClick();
        if (insertIdx !== null)
            dotNet.invokeMethodAsync("DropAsync", name, insertIdx);
    }

    // The click that follows the release would sort the column the drag started on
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
            end();
    }

    // Esc ends the drag, and goes no further: a dialog around the grid would close
    function onKey(evt) {
        if (evt.key === "Escape" && drag) {
            evt.stopPropagation();
            evt.preventDefault();
            end();
        }
    }

    function end() {
        if (drag) {
            clearInterval(drag.timer);
            drag.observer?.disconnect();
            drag.marker.remove();
            head.classList.remove("glazor-col-dragging");
            head.querySelectorAll("th.glazor-col-dragged").forEach(th => th.classList.remove("glazor-col-dragged"));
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
