const listeners = new WeakMap();

export function attach(dialog, dotnet) {
    const tree = dialog.closest(".sidebar").querySelector(".tree-pane-scroll");
    const controller = new AbortController();
    const options = { signal: controller.signal };
    listeners.set(dialog, controller);

    async function open(event, keyboard) {
        event.preventDefault();
        const row = event.target.closest("[data-tree-path]");
        if (event.target.closest(".rejection-group > button")) return;
        const bounds = (row ?? tree).getBoundingClientRect();
        const x = keyboard ? bounds.left : event.clientX;
        const y = keyboard ? bounds.bottom : event.clientY;
        if (!await dotnet.invokeMethodAsync("SetTarget", row?.dataset.treePath ?? ".")) return;
        if (!dialog.isConnected || dialog.open) return;
        dialog.showModal();
        dialog.style.left = Math.max(0, Math.min(x, innerWidth - dialog.offsetWidth)) + "px";
        dialog.style.top = Math.max(0, Math.min(y, innerHeight - dialog.offsetHeight)) + "px";
    }

    let source = null;
    tree.addEventListener("dragstart", event => {
        source = event.target.closest(".file[draggable=true]")?.dataset.treePath;
        if (source) {
            const filename = source.split(/[\\/]/).pop();
            const download = new URL("download", document.baseURI);
            download.searchParams.set("path", source);
            event.dataTransfer.setData("DownloadURL", `application/octet-stream:${filename}:${download.href}`);
            event.dataTransfer.effectAllowed = "copyMove";
        }
    }, options);
    tree.addEventListener("dragend", () => { source = null; }, options);

    function destination(event) {
        if (event.target.closest(".rejection-group > button")) return null;
        const row = event.target.closest("[data-tree-path]");
        return row ? (row.classList.contains("folder") ? row.dataset.treePath : null) : ".";
    }

    tree.addEventListener("dragover", event => {
        if (source && destination(event)) {
            event.preventDefault();
            event.dataTransfer.dropEffect = "move";
        }
    }, options);
    tree.addEventListener("drop", event => {
        const folder = destination(event);
        if (!source || !folder) return;
        event.preventDefault();
        const path = source;
        source = null;
        dotnet.invokeMethodAsync("MoveFile", path, folder);
    }, options);

    tree.addEventListener("contextmenu", event => open(event, !event.button), options);
    tree.addEventListener("keydown", event => {
        const shortcut = event.ctrlKey && !event.altKey && !event.shiftKey && !event.metaKey && event.key === " ";
        if (shortcut || event.key === "ContextMenu" || (event.shiftKey && event.key === "F10")) open(event, true);
    }, options);
    dialog.addEventListener("click", event => {
        if (event.target === dialog) dialog.close();
    }, options);
}

export function close(dialog) {
    dialog.close();
}

export function detach(dialog) {
    listeners.get(dialog)?.abort();
    listeners.delete(dialog);
}