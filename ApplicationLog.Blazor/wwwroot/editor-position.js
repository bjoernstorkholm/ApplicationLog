function updateEditorPosition(event) {
    const editor = event.target;
    if (!(editor instanceof HTMLTextAreaElement)) return;
    const position = editor.closest(".log-preview")?.querySelector("[data-editor-position]");
    if (!position) return;
    const caret = editor.selectionDirection === "backward" ? editor.selectionStart : editor.selectionEnd;
    const prefix = editor.value.slice(0, caret);
    const line = 1 + (prefix.match(/\n/g)?.length ?? 0);
    position.textContent = `Line ${line}, Column ${caret - prefix.lastIndexOf("\n")}`;
}

for (const event of ["selectionchange", "focusin", "input", "select", "keyup", "pointerup"]) {
    document.addEventListener(event, updateEditorPosition, true);
}