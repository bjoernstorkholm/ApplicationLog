const listeners = new WeakMap();

export function attach(dialog, dotnet) {
    const tree = dialog.closest(".sidebar").querySelector(".tree-pane-scroll");
    const controller = new AbortController();
    const options = { signal: controller.signal };
    listeners.set(dialog, controller);

    async function open(event, keyboard) {
        event.preventDefault();
        const row = event.target.closest("[data-tree-path]");
        const bounds = (row ?? tree).getBoundingClientRect();
        const x = keyboard ? bounds.left : event.clientX;
        const y = keyboard ? bounds.bottom : event.clientY;
        if (!await dotnet.invokeMethodAsync("SetTarget", row?.dataset.treePath ?? ".")) return;
        if (!dialog.isConnected || dialog.open) return;
        dialog.showModal();
        dialog.style.left = Math.max(0, Math.min(x, innerWidth - dialog.offsetWidth)) + "px";
        dialog.style.top = Math.max(0, Math.min(y, innerHeight - dialog.offsetHeight)) + "px";
    }

    tree.addEventListener("contextmenu", event => open(event, !event.button), options);
    tree.addEventListener("keydown", event => {
        if (event.key === "ContextMenu" || (event.shiftKey && event.key === "F10")) open(event, true);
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