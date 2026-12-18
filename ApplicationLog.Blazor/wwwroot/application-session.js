const sessions = new Map();
const prefix = "ApplicationLog:session:";

function read(root) {
    try {
        const stored = JSON.parse(localStorage.getItem(prefix + root));
        return stored && typeof stored === "object" ? stored : {};
    } catch {
        return {};
    }
}

function write(root, value) {
    try {
        localStorage.setItem(prefix + root, JSON.stringify(value));
    } catch {
        // Session persistence is optional when browser storage is unavailable.
    }
}

export function load(root) {
    return read(root).state ?? null;
}

function offset(value) {
    return Number.isFinite(value) && value > 0 ? value : 0;
}

function frameWindow(frame) {
    try {
        return frame?.contentWindow?.document?.documentElement ? frame.contentWindow : null;
    } catch {
        return null;
    }
}

function zoomGesture(event, pane, dotnet) {
    if (!event.ctrlKey || event.altKey || event.metaKey || !dotnet) {
        return;
    }

    const step = event.type === "wheel"
        ? Math.sign(-event.deltaY)
        : ({ "+": 1, "=": 1, "-": -1, "0": 0 })[event.key];
    if (step === undefined || (step === 0 && event.type === "wheel")) {
        return;
    }

    event.preventDefault();
    dotnet.invokeMethodAsync("ChangeZoom", pane, step).catch(() => {});
}

function navigateTree(event, tree, dotnet) {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey || !dotnet ||
        !["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"].includes(event.key)) {
        return;
    }

    const row = event.target instanceof Element ? event.target.closest(".tree-row") : null;
    if (!row || !tree.contains(row)) {
        return;
    }

    event.preventDefault();
    const expanded = row.getAttribute("aria-expanded");
    if ((event.key === "ArrowRight" && expanded === "false") ||
        (event.key === "ArrowLeft" && expanded === "true")) {
        if (row.hasAttribute("data-tree-path"))
            dotnet.invokeMethodAsync("ToggleTreeRow", row.dataset.treePath).catch(() => {});
        else
            row.click();
        return;
    }

    let target;
    if (event.key === "ArrowRight") {
        target = row.parentElement.querySelector(":scope > ul > li > .tree-row");
    } else if (event.key === "ArrowLeft") {
        target = row.parentElement.parentElement.closest("li")?.querySelector(":scope > .tree-row");
    } else {
        const rows = [...tree.querySelectorAll(".tree-row")];
        target = rows[rows.indexOf(row) + (event.key === "ArrowUp" ? -1 : 1)];
    }

    if (target) {
        target.focus({ preventScroll: true });
        if (target.hasAttribute("data-tree-path"))
            dotnet.invokeMethodAsync("SelectTreeRow", target.dataset.treePath).catch(() => {});
    }
}

function focusRestoredFolder(tree, dotnet) {
    const selected = tree.querySelector('.tree-row[aria-pressed="true"]');
    if (selected) {
        revealSelectedTreeRow(tree, true);
        return;
    }

    const expanded = '.tree-row[aria-expanded="true"]';
    let folder;
    // With no selection in an open branch, use the first folder at the deepest open level.
    const children = `:scope > ul > li > ${expanded}`;
    let level = Array.from(tree.querySelectorAll(children));
    while (level.length) {
        folder = level.find(row => row.hasAttribute("data-tree-path")) ?? folder;
        level = level.flatMap(row => Array.from(row.parentElement.querySelectorAll(children)));
    }

    if (folder) {
        folder.focus({ preventScroll: true });
        if (folder.hasAttribute("data-tree-path"))
            dotnet.invokeMethodAsync("SelectStartupFolder", folder.dataset.treePath).catch(() => {});
    }
}

export function attach(root, tree, preview, dotnet) {
    const old = sessions.get(root);
    if (old?.tree === tree) {
        return;
    }
    old?.dispose();

    const start = read(root);
    let state = start.state;
    let paneWidth = start.paneWidth;
    let previewPosition = start.previewPosition;
    let treePosition = start.treePosition;
    let rows = tree.querySelectorAll(".tree-row");
    let visibleRows = [];
    let frame;
    let frameEvents;
    let pendingFramePosition = previewPosition;
    let saveTimer;
    let restoring = true;
    const events = new AbortController();
    const { signal } = events;

    function persist() {
        clearTimeout(saveTimer);
        write(root, { state, treePosition, previewPosition, paneWidth });
    }

    function captureTree() {
        treePosition = [tree.scrollLeft, tree.scrollTop];
        visibleRows = [];
        if (!tree.scrollTop) return;

        const top = tree.getBoundingClientRect().top + tree.clientTop;
        let first = 0;
        let end = rows.length;
        while (first < end) {
            const middle = Math.floor((first + end) / 2);
            if (rows[middle].getBoundingClientRect().bottom <= top) first = middle + 1;
            else end = middle;
        }
        for (let i = first; i < rows.length; i++) {
            const y = rows[i].getBoundingClientRect().top - top;
            if (y >= tree.clientHeight) break;
            visibleRows.push({ row: rows[i], y });
        }
    }

    function capturePreview() {
        const inner = frameWindow(frame);
        previewPosition = inner
            ? [inner.scrollX, inner.scrollY]
            : [preview.scrollLeft, preview.scrollTop];
    }

    function scheduledCapture(capture) {
        if (restoring) {
            return;
        }
        capture();
        clearTimeout(saveTimer);
        saveTimer = setTimeout(persist, 120);
    }

    function connectFrame() {
        frameEvents?.abort();
        frameEvents = new AbortController();
        const signal = frameEvents.signal;
        const inner = frameWindow(frame);
        if (!inner) {
            return;
        }
        // The preview's document can be replaced after Blazor inserts the iframe.
        if (pendingFramePosition && inner.location.href !== "about:blank" && inner.document.readyState === "complete") {
            inner.scrollTo(offset(pendingFramePosition[0]), offset(pendingFramePosition[1]));
            pendingFramePosition = null;
        }
        inner.addEventListener("scroll", () => scheduledCapture(capturePreview), { signal, passive: true });
        inner.addEventListener("wheel", event => zoomGesture(event, "preview", dotnet), { signal, passive: false });
        inner.addEventListener("keydown", event => zoomGesture(event, "preview", dotnet), { signal });
    }

    function updateFrame() {
        const current = preview.querySelector("[data-session-scroll-frame]");
        if (current === frame) {
            return;
        }
        frameEvents?.abort();
        frame = current;
        if (frame) {
            frame.addEventListener("load", connectFrame, { signal });
            connectFrame();
        }
    }

    function zoomEvents(element, pane) {
        element.addEventListener("wheel", event => zoomGesture(event, pane, dotnet), { signal, passive: false });
        element.addEventListener("keydown", event => zoomGesture(event, pane, dotnet), { signal });
    }

    function guardPathClick(event) {
        const anchor = event.target instanceof Element ? event.target.closest("a.path-link") : null;
        const selected = window.getSelection();
        if (anchor && selected && !selected.isCollapsed &&
            Array.from({ length: selected.rangeCount }, (_, index) => selected.getRangeAt(index))
                .some(range => range.intersectsNode(anchor))) {
            event.preventDefault();
            event.stopPropagation();
        }
    }

    document.addEventListener("click", guardPathClick, { capture: true, signal });
    const treePane = tree.closest(".sidebar") ?? tree;
    zoomEvents(treePane, "tree");
    tree.addEventListener("keydown", event => navigateTree(event, tree, dotnet), { signal });
    const workspace = tree.closest(".workspace");
    const divider = workspace?.querySelector(".pane-divider");
    zoomEvents(preview.closest(".preview") ?? preview, "preview");
    if (divider) {
        function setPaneWidth(width) {
            paneWidth = Math.min(70, Math.max(20, width));
            workspace.style.setProperty("--tree-pane-width", paneWidth + "%");
            divider.setAttribute("aria-valuenow", String(Math.round(paneWidth)));
        }

        if (Number.isFinite(paneWidth)) {
            setPaneWidth(paneWidth);
        }
        divider.addEventListener("pointerdown", event => {
            if (event.button === 0) {
                divider.setPointerCapture(event.pointerId);
            }
        }, { signal });
        divider.addEventListener("pointermove", event => {
            if (divider.hasPointerCapture(event.pointerId)) {
                const bounds = workspace.getBoundingClientRect();
                if (bounds.width > 0) {
                    setPaneWidth(100 * (event.clientX - bounds.left) / bounds.width);
                }
            }
        }, { signal });
        divider.addEventListener("lostpointercapture", persist, { signal });
        divider.addEventListener("keydown", event => {
            if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
                const width = paneWidth ?? 100 * treePane.clientWidth / workspace.clientWidth;
                setPaneWidth(width + (event.key === "ArrowRight" ? 2 : -2));
                event.preventDefault();
                persist();
            }
        }, { signal });
    }
    tree.addEventListener("scroll", () => scheduledCapture(captureTree), { signal, passive: true });
    preview.addEventListener("scroll", () => scheduledCapture(capturePreview), { signal, passive: true });
    window.addEventListener("pagehide", () => {
        if (!restoring) {
            captureTree();
            if (!pendingFramePosition) {
                capturePreview();
            }
        }
        persist();
    }, { signal });
    const resize = new ResizeObserver(() => {
        if (!restoring) revealSelectedTreeRow(tree);
    });
    resize.observe(tree, { box: "border-box" });
    const fileRefresh = new MutationObserver(changes => {
        if (!restoring && changes.some(change => change.target === tree && change.type === "attributes")) {
            const top = tree.getBoundingClientRect().top + tree.clientTop;
            // A renamed or re-sorted row can move on its own. Use the middle displacement
            // of the surviving visible rows so one moved row cannot pull the viewport away.
            const positions = visibleRows.filter(({ row }) => row.isConnected)
                .map(({ row, y }) => tree.scrollTop + row.getBoundingClientRect().top - top - y)
                .sort((a, b) => a - b);
            tree.scrollTo(offset(treePosition?.[0]),
                positions[Math.floor(positions.length / 2)] ?? offset(treePosition?.[1]));
        }
        rows = tree.querySelectorAll(".tree-row");
        if (!restoring) captureTree();
    });
    fileRefresh.observe(tree, { childList: true, subtree: true, attributes: true, attributeFilter: ["data-file-revision"] });
    const mutation = new MutationObserver(updateFrame);
    mutation.observe(preview, { childList: true, subtree: true });
    updateFrame();

    requestAnimationFrame(() => {
        tree.scrollTo(offset(treePosition?.[0]), offset(treePosition?.[1]));
        preview.scrollTo(offset(previewPosition?.[0]), offset(previewPosition?.[1]));
        requestAnimationFrame(() => {
            restoring = false;
            focusRestoredFolder(tree, dotnet);
        });
    });

    sessions.set(root, {
        tree,
        update(value) {
            if (state?.previewPath !== value.previewPath) {
                previewPosition = [0, 0];
                pendingFramePosition = null;
                preview.scrollTo(0, 0);
            }
            state = value;
            persist();
        },
        dispose() {
            persist();
            resize.disconnect();
            fileRefresh.disconnect();
            mutation.disconnect();
            frameEvents?.abort();
            events.abort();
        }
    });
}

export function revealSelectedTreeRow(tree, focus = false) {
    const row = tree.querySelector('.tree-row[aria-pressed="true"]');
    if (!row) {
        return;
    }

    if (focus) row.focus({ preventScroll: true });
    const bounds = row.getBoundingClientRect();
    const top = tree.getBoundingClientRect().top + tree.clientTop;
    const bottom = top + tree.clientHeight;
    if (bounds.top < top || bounds.height > tree.clientHeight) {
        tree.scrollTop += bounds.top - top;
    } else if (bounds.bottom > bottom) {
        tree.scrollTop += bounds.bottom - bottom;
    }
}

export function save(root, state) {
    if (sessions.has(root)) {
        sessions.get(root).update(state);
    } else {
        write(root, { ...read(root), state });
    }
}

export function detach(root, tree) {
    const session = sessions.get(root);
    if (session?.tree === tree || (session?.tree && !session.tree.isConnected)) {
        session.dispose();
        sessions.delete(root);
    }
}