"""Run with python after installing Playwright, Chromium and the .NET 10 SDK."""
from pathlib import Path
from tempfile import TemporaryDirectory
import io
import zipfile
import os
import subprocess
import time
import urllib.request

from playwright.sync_api import expect, sync_playwright


def verify_startup_progress(browser, url, root):
    # Hold session interop until the browser has actually rendered the progress bar.
    for unavailable in (False, True):
        page = browser.new_page()
        try:
            page.goto(url)
            query = page.get_by_role("searchbox")
            query.fill("Archive")
            expect(page.locator('.tree-row[data-tree-path="Company"]')).to_have_count(0)
            expect(page.locator('.tree-row[data-tree-path="Archive"]')).to_be_visible()
            page.wait_for_function("""() => Object.keys(localStorage).some(key =>
                key.startsWith('ApplicationLog:session:') &&
                JSON.parse(localStorage[key])?.state?.searchText === 'Archive')""")
            requests = []
            page.route("**/application-session.js", lambda route: requests.append(route))
            with page.expect_request("**/application-session.js"):
                page.reload(wait_until="domcontentloaded")
            progress = page.get_by_role("progressbar", name="Restoring previous session")
            expect(progress).to_be_visible()
            panel = page.get_by_role("status").filter(has=progress)
            for width, height in ((1100, 800), (720, 500)):
                page.set_viewport_size({"width": width, "height": height})
                box = panel.bounding_box()
                assert abs(box["x"] + box["width"] / 2 - width / 2) <= 1
                assert abs(box["y"] + box["height"] / 2 - height / 2) <= 1
            assert progress.get_attribute("value") is None
            if unavailable:
                requests[0].abort()
            else:
                requests[0].continue_()
            expect(progress).to_have_count(0)
            expect(page.get_by_role("link", name=str(root), exact=True)).to_be_visible()
            expect(query).to_have_value("" if unavailable else "Archive")
            expect(page.locator('.tree-row[data-tree-path="Archive"]')).to_have_count(0 if unavailable else 1)
            expect(page.locator('.tree-row[data-tree-path="Company"]')).to_have_count(1 if unavailable else 0)
        finally:
            page.close()


def verify_theme(page):
    selector = page.get_by_role("combobox", name="Color theme")
    expect(selector).to_have_value("light")
    for theme, background in (("dark", "rgb(0, 0, 0)"), ("light", "rgb(243, 245, 247)")):
        selector.select_option(theme)
        expect(page.locator("html")).to_have_css("background-color", background)
        page.wait_for_function("""dark => Object.keys(localStorage).some(key =>
            key.startsWith('ApplicationLog:session:') &&
            JSON.parse(localStorage[key])?.state?.darkMode === dark)""", arg=theme == "dark")
        page.reload()
        expect(selector).to_be_enabled()
        expect(selector).to_have_value(theme)
        expect(page.locator("html")).to_have_css("background-color", background)


def verify_startup(page):
    folder = page.locator(".tree-pane-scroll").get_by_role("button", name="Company", exact=False)
    nested = page.locator('.tree-row[data-tree-path="Company/Interview"]')
    document = page.get_by_role("button", name="notes.txt", exact=False)
    for filtered in (False, True):
        if filtered:
            page.get_by_role("searchbox").fill("Interview")
            expect(page.locator('[data-tree-path="Archive"]')).to_have_count(0)
            expect(folder).to_have_attribute("aria-expanded", "true")
            expect(nested).to_have_attribute("aria-expanded", "true")
        else:
            folder.click()
            nested.click()
        document.click()
        expect(document).to_have_attribute("aria-pressed", "true")
        page.wait_for_function(
            """() => Object.keys(localStorage).some(key =>
                JSON.parse(localStorage[key])?.state?.selectedTreePath?.endsWith('notes.txt'))"""
        )
        page.reload()
        expect(document).to_be_focused()
        expect(document).to_have_attribute("aria-pressed", "true")
        expect(nested).to_have_attribute("aria-expanded", "true")
        expect(page.get_by_role("heading", name="notes.txt")).to_be_visible()
        document.press("ArrowUp")
        expect(nested).to_be_focused()
        nested.press("ArrowRight")
        expect(document).to_be_focused()

    # Reopen an older session saved before filtered expansion was recorded.
    page.wait_for_function(
        """() => Object.keys(localStorage).some(key =>
            JSON.parse(localStorage[key])?.state?.selectedTreePath?.endsWith('notes.txt'))"""
    )
    page.add_init_script("""(() => {
        for (const key of Object.keys(localStorage)) {
            if (key.startsWith('ApplicationLog:session:')) {
                const session = JSON.parse(localStorage[key]);
                delete session.state.searchExpandedFolders;
                localStorage.setItem(key, JSON.stringify(session));
            }
        }
    })()""")
    page.reload()
    expect(document).to_be_focused()
    expect(document).to_have_attribute("aria-pressed", "true")

    # The folder selection and the last document preview can be different.
    nested.click()
    expect(nested).to_have_attribute("aria-pressed", "true")
    page.wait_for_function(
        """() => Object.keys(localStorage).some(key => {
            const state = JSON.parse(localStorage[key])?.state;
            return state?.selectedTreePath?.endsWith('Interview') && state.previewPath?.endsWith('notes.txt');
        })"""
    )
    page.reload()
    expect(document).to_be_focused()
    expect(document).to_have_attribute("aria-pressed", "true")
    expect(page.get_by_role("heading", name="notes.txt")).to_be_visible()

    folder.click()
    expect(folder).to_be_focused()
    expect(folder).to_have_attribute("aria-pressed", "true")
    expect(page.get_by_role("heading", name="Upload files to Company")).to_be_visible()

    page.get_by_role("searchbox").fill("")
    archive = page.locator(".tree-pane-scroll").get_by_role("button", name="Archive", exact=False)
    archive.click()
    expect(archive).to_be_focused()
    expect(archive).to_have_attribute("aria-pressed", "true")
    expect(page.get_by_role("heading", name="Upload files to Archive")).to_be_visible()
    page.reload()
    expect(archive).to_be_focused()
    expect(page.get_by_role("heading", name="Upload files to Archive")).to_be_visible()

    first = archive.locator("..").get_by_role("button", name="log.txt", exact=False)
    first.click()
    editor = page.get_by_role("textbox", name="Log contents")
    editor.fill("One\nTwo")
    expect(page.locator("[data-editor-position]")).to_have_text("Line 2, Column 4")
    editor.press("Home")
    expect(page.locator("[data-editor-position]")).to_have_text("Line 2, Column 1")
    editor.fill("First")
    first.press("ArrowLeft")
    expect(archive).to_be_focused()
    expect(archive).to_have_attribute("aria-pressed", "true")
    archive.press("ArrowLeft")
    expect(archive).to_have_attribute("aria-expanded", "false")
    archive.press("ArrowRight")
    expect(archive).to_have_attribute("aria-expanded", "true")
    archive.press("ArrowRight")
    first_child = archive.locator("..").locator("ul .tree-row").first
    expect(first_child).to_be_focused()
    expect(first_child).to_have_attribute("aria-pressed", "true")


def verify_resize(page):
    # Shrink the viewport with a selected row below the new fold.
    page.get_by_role("searchbox").fill("")
    page.set_viewport_size({"width": 1000, "height": 1000})
    last = page.get_by_role("button", name="zz-last.txt", exact=False)
    last.click()
    expect(last).to_have_attribute("aria-pressed", "true")
    page.set_viewport_size({"width": 1000, "height": 500})
    expect(last).to_be_in_viewport(ratio=0.95)
    expect(last).to_be_focused()


def verify_company_upload(page, root):
    company = page.locator(".tree-pane-scroll").get_by_role("button", name="Company", exact=False)
    company.click()
    chooser = page.get_by_label("Choose files for Company")
    choice = page.locator(".upload-choice")
    expect(choice).to_have_text("Choose files…")
    expect(choice).to_have_css("background-color", "rgb(20, 100, 81)")
    chooser.focus()
    expect(choice).to_have_css("outline-style", "solid")
    with page.expect_file_chooser() as picker:
        chooser.click()
    picker.value.set_files([
        {"name": "new.txt", "mimeType": "text/plain", "buffer": b"First"},
        {"name": "second.txt", "mimeType": "text/plain", "buffer": b"Second"},
    ])
    expect(page.get_by_role("status").filter(has_text="Added 2 of 2")).to_be_visible()
    expect(page.get_by_role("button", name="new.txt", exact=False)).to_be_visible()
    archive = io.BytesIO()
    with zipfile.ZipFile(archive, "w") as zip_file:
        zip_file.writestr("nested/offer.txt", "Example offer")
    chooser.set_input_files({"name": "documents.zip", "mimeType": "application/zip", "buffer": archive.getvalue()})
    expect(page.get_by_role("status").filter(has_text="Added 1 of 1")).to_be_visible()
    assert not (root / "Company/documents.zip").exists()
    assert (root / "Company/nested/offer.txt").read_text() == "Example offer"
    chooser.set_input_files({"name": "new.txt", "mimeType": "text/plain", "buffer": b"Duplicate"})
    expect(page.get_by_role("status").filter(has_text="Could not add new.txt")).to_be_visible()
    assert (root / "Company" / "new.txt").read_bytes() == b"First"

    page.locator(".tree-pane-scroll").get_by_role("button", name="Archive", exact=False).click()
    target = page.get_by_label("Choose files for Archive")
    box = target.bounding_box()
    with TemporaryDirectory() as source:
        dropped = Path(source) / "dropped.txt"
        dropped.write_bytes(b"Dropped")
        session = page.context.new_cdp_session(page)
        data = {"items": [], "files": [str(dropped)], "dragOperationsMask": 1}
        for event in ("dragEnter", "dragOver", "drop"):
            session.send("Input.dispatchDragEvent", {
                "type": event, "x": box["x"] + box["width"] / 2,
                "y": box["y"] + box["height"] / 2, "data": data
            })
        expect(page.get_by_role("button", name="dropped.txt", exact=False)).to_be_visible()
        assert (root / "Archive" / "dropped.txt").read_bytes() == b"Dropped"
        assert not (root / "Company" / "dropped.txt").exists()
        session.detach()


def verify_file_events(page, root):
    search = page.get_by_role("searchbox")
    search.fill("Archive")
    expect(page.locator('.tree-row[data-tree-path="Company"]')).to_have_count(0)
    archive = page.locator(".tree-row").filter(has_text="Archive").first
    expect(archive).to_have_attribute("aria-expanded", "false")
    archive.click()
    keep = page.get_by_role("button", name="another.txt", exact=False)
    keep.click()
    added = root / "Archive" / "watched.txt"
    added.write_text("External", encoding="utf-8")
    row = page.get_by_role("button", name="watched.txt", exact=False)
    expect(row).to_be_visible()
    expect(keep).to_be_focused()
    timestamp = row.locator("time")
    previous = timestamp.get_attribute("datetime")
    os.utime(added, (1_650_000_000, 1_650_000_000))
    expect(timestamp).not_to_have_attribute("datetime", previous)
    renamed = added.rename(added.with_name("renamed.txt"))
    expect(row).to_have_count(0)
    renamed_row = page.get_by_role("button", name="renamed.txt", exact=False)
    expect(renamed_row).to_be_visible()
    renamed.unlink()
    expect(renamed_row).to_have_count(0)
    expect(keep).to_have_attribute("aria-pressed", "true")
    expect(search).to_have_value("Archive")


def verify_folder_focus_after_reorder(page, root):
    search = page.get_by_role("searchbox")
    search.fill("")
    company = page.locator('.tree-row[data-tree-path="Company"]')
    expect(company).to_be_visible()
    page.get_by_role("radio", name="Date modified").check()
    page.get_by_role("radio", name="Ascending").click()

    marker = root / "Company" / "date-sort.txt"
    marker.touch()
    reference = root / "Archive" / "reference.txt"
    reference.touch()
    os.utime(reference, (2_000_000_000, 2_000_000_000))

    for index in range(35):
        sibling = root / f"Sorted-{index}"
        sibling.mkdir()
        os.utime(sibling, (2_000_000_000, 2_000_000_000))

    def move_company(timestamp, first, second):
        marker.write_text(str(timestamp), encoding="utf-8")
        os.utime(marker, (timestamp, timestamp))
        page.wait_for_function(
            """([first, second]) => {
                const paths = [...document.querySelectorAll('ul.tree > li > .tree-row')]
                    .map(row => row.dataset.treePath);
                return paths.includes(first) && paths.indexOf(first) < paths.indexOf(second);
            }""", arg=[first, second])

    move_company(1_990_000_000, "Company", "Archive")
    # The initial sort order can already match while the watcher is still loading fixture rows.
    expect(page.locator('.tree-row[data-tree-path^="Sorted-"]')).to_have_count(35)
    company.click()
    expect(company).to_have_attribute("aria-pressed", "true")
    tree = page.locator(".tree-pane-scroll")
    # Anchor a stationary sibling. A child of Company moves together with its parent.
    anchor_row = tree.locator('[data-tree-path="Sorted-0"]')
    anchor = anchor_row.evaluate("""row => {
        const tree = row.closest(".tree-pane-scroll");
        const top = tree.getBoundingClientRect().top + tree.clientTop;
        tree.scrollTop += row.getBoundingClientRect().top - top + 8;
        return {path: row.dataset.treePath, y: row.getBoundingClientRect().top - top};
    }""")
    assert -10 <= anchor["y"] < 0

    def expect_position():
        page.evaluate("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))")
        current = anchor_row.evaluate("""row => {
            const tree = row.closest(".tree-pane-scroll");
            return row.getBoundingClientRect().top - tree.getBoundingClientRect().top - tree.clientTop;
        }""")
        assert abs(current - anchor["y"]) <= 1, f"Visible row {anchor['path']} moved from {anchor['y']} to {current}"
        expect(company).to_have_attribute("aria-pressed", "true")

    move_company(2_010_000_000, "Archive", "Company")
    expect(company).to_be_focused()
    expect_position()
    added = root / "Company" / "external.txt"
    added.write_text("external", encoding="utf-8")
    row = company.locator("..").get_by_role("button", name="external.txt")
    expect(row).to_have_count(1)
    expect_position()
    renamed = added.rename(added.with_name("renamed-external.txt"))
    renamed_row = company.locator("..").get_by_role("button", name="renamed-external.txt")
    expect(renamed_row).to_have_count(1)
    expect_position()
    renamed.unlink()
    expect(renamed_row).to_have_count(0)
    expect_position()
    search.focus()
    move_company(1_990_000_000, "Company", "Archive")
    expect(search).to_be_focused()
    expect_position()


def verify_tree_actions(page, root):
    tree = page.locator(".tree-pane-scroll")
    page.get_by_role("searchbox").fill("")
    company = tree.locator('[data-tree-path="Company"]')
    expect(company).to_be_visible()
    company.click()
    target = tree.locator('[data-tree-path="Company/Interview"]')
    dialog = page.get_by_role("dialog", name="Tree actions")
    target.click(button="right")
    expect(dialog.get_by_role("button", name="Open folder in File Explorer")).to_be_visible()
    if os.name != "nt":
        dialog.get_by_role("button", name="Open folder in File Explorer").click()
        expect(page.get_by_role("alert")).to_have_text("Opening folders in File Explorer is available on Windows.")
        target.click(button="right")
    page.once("dialog", lambda prompt: prompt.accept("Meeting"))
    dialog.get_by_role("button", name="New folder…").click()
    expect(dialog).to_be_hidden()
    assert (root / "Company" / "Interview" / "Meeting").is_dir()
    target.click()
    folder = tree.locator('[data-tree-path="Company/Interview/Meeting"]')
    folder.focus()
    folder.press("Control+Space")
    expect(dialog.locator("strong")).to_have_text("Meeting")
    expect(dialog.locator("strong")).to_have_css("background-color", "rgb(22, 44, 42)")
    page.once("dialog", lambda prompt: prompt.accept("notes.txt"))
    dialog.get_by_role("button", name="New file…").click()
    expect(dialog).to_be_hidden()
    folder.click()
    note = tree.locator('[data-tree-path="Company/Interview/Meeting/notes.txt"]')
    note.click(button="right")
    dialog.get_by_label("Add files").set_input_files(
        {"name": "agenda.txt", "mimeType": "text/plain", "buffer": b"Agenda"})
    expect(dialog).to_be_hidden()
    assert (root / "Company" / "Interview" / "Meeting" / "agenda.txt").read_bytes() == b"Agenda"
    note.click(button="right")
    page.once("dialog", lambda prompt: prompt.dismiss())
    dialog.get_by_role("button", name="Delete…").click()
    expect(dialog).to_be_hidden()
    assert (root / "Company" / "Interview" / "Meeting" / "notes.txt").exists()
    note.click(button="right")
    page.once("dialog", lambda prompt: prompt.accept())
    dialog.get_by_role("button", name="Delete…").click()
    expect(note).to_have_count(0)
    folder.click(button="right")
    messages = []
    def confirm_folder(prompt):
        messages.append(prompt.message)
        prompt.accept()
    page.once("dialog", confirm_folder)
    dialog.get_by_role("button", name="Delete…").click()
    expect(folder).to_have_count(0)
    assert messages == ["Delete folder “Meeting” and all its contents?\nCompany/Interview/Meeting"]
    assert (root / "Company" / "Interview" / "notes.txt").read_text() == "Fixture"
    tree.focus()
    tree.press("Shift+F10")
    expect(dialog).to_be_visible()
    expect(dialog.get_by_role("button", name="Delete…")).to_have_count(0)
    dialog.press("Escape")
    expect(dialog).to_be_hidden()


def main():
    repo = Path(__file__).resolve().parents[1]
    url = "http://localhost:5176"
    with TemporaryDirectory() as root:
        nested = Path(root) / "Company" / "Interview"
        nested.mkdir(parents=True)
        (Path(root) / "Company" / "Other").mkdir()
        archive = Path(root) / "Archive"
        archive.mkdir()
        for index in range(50):
            (Path(root) / f"row-{index}.txt").touch()
        (Path(root) / "zz-last.txt").touch()
        (archive / "log.txt").write_text("First", encoding="utf-8")
        (archive / "another.txt").write_text("Second", encoding="utf-8")
        (archive / "decision.txt").write_text("AFSLAG", encoding="utf-8")
        (nested / "notes.txt").write_text("Fixture", encoding="utf-8")
        # Set explicit times so these assertions also hold across a minute boundary.
        for filename in ("row-0.txt", "row-1.txt"):
            os.utime(Path(root) / filename, (946684800, 946684800))
        os.utime(Path(root) / "row-2.txt", (946684860, 946684860))
        app = subprocess.Popen(
            ["dotnet", "run", "--project", "ApplicationLog.Blazor", "--no-launch-profile"],
            cwd=repo,
            env={**os.environ, "ApplicationsFolder": root},
        )
        try:
            deadline = time.monotonic() + 120
            while app.poll() is None:
                try:
                    with urllib.request.urlopen(url, timeout=1):
                        break
                except OSError:
                    pass
                if time.monotonic() > deadline:
                    raise TimeoutError("ApplicationLog did not start with the test fixture")
                time.sleep(0.2)
            else:
                raise RuntimeError(f"ApplicationLog exited with code {app.returncode}")

            with sync_playwright() as playwright:
                browser = playwright.chromium.launch(executable_path=os.getenv("CHROMIUM_PATH"))
                verify_startup_progress(browser, url, root)
                page = browser.new_page()
                page.goto(url)
                expect(page.get_by_role("link", name=root, exact=True)).to_be_visible()
                verify_theme(page)
                query = page.get_by_label("Search names and document text")
                query.fill("fixture")
                expect(page.locator('[data-tree-path="Archive"]')).to_have_count(0)
                page.locator('[data-tree-path="Company/Interview/notes.txt"]').click()
                expect(page.locator(".search-document mark")).to_have_text("Fixture")
                query.fill("NOTES")
                expect(page.locator(".tree-row mark")).to_have_text("notes")
                expect(page.locator(".document-header h2 mark")).to_have_text("notes")
                query.fill("")
                expect(page.locator(".document-frame")).to_be_visible()
                expect(page.locator(".tree-row mark")).to_have_count(0)
                page.close()
                page = browser.new_page()
                page.goto(url)
                expect(page.get_by_role("link", name=root, exact=True)).to_be_visible()
                flagged = page.locator('[data-tree-path="row-0.txt"]')
                expect(flagged).to_have_css("color", "rgb(170, 24, 24)")
                expect(flagged).to_have_attribute("title", "Other files in this folder share this modification minute.")
                expect(page.locator('[data-tree-path="row-2.txt"]')).not_to_have_attribute("data-ats-alert", "true")
                group = page.locator("ul.tree > li.rejection-group:last-child")
                disclosure = group.locator(":scope > button")
                expect(disclosure).to_have_accessible_name("Rejected (1)")
                expect(disclosure.locator(".tree-icon")).to_have_css("color", "rgb(170, 24, 24)")
                rejected = group.locator('[data-tree-path="Archive"]')
                expect(disclosure).to_have_attribute("aria-expanded", "false")
                disclosure.click()
                expect(rejected).to_be_visible()
                page.wait_for_function("""() => Object.keys(localStorage).some(key =>
                    JSON.parse(localStorage[key])?.state?.expandedFolders?.includes(':rejected'))""")
                page.reload()
                expect(disclosure).to_have_attribute("aria-expanded", "true")
                expect(rejected.locator(".tree-icon")).to_have_css("color", "rgb(170, 24, 24)")
                disclosure.click()
                expect(rejected).to_have_count(0)
                expect(disclosure).to_have_accessible_name("Rejected (1)")
                page.wait_for_function("""() => Object.keys(localStorage).some(key => {
                    const folders = JSON.parse(localStorage[key])?.state?.expandedFolders;
                    return folders && !folders.includes(':rejected');
                })""")
                page.reload()
                expect(disclosure).to_have_attribute("aria-expanded", "false")
                disclosure.press("ArrowRight")
                expect(rejected).to_be_visible()
                second_rejection = Path(root) / "Other decision"
                second_rejection.mkdir()
                response = second_rejection / "response.txt"
                response.write_text("rejected", encoding="utf-8")
                members = group.locator(":scope > ul > li > [data-tree-path]")
                expect(members).to_have_count(2)
                expect(disclosure).to_have_accessible_name("Rejected (2)")
                page.get_by_role("radio", name="Descending").click()
                expect(members.first).to_have_attribute("data-tree-path", "Other decision")
                page.get_by_role("radio", name="Ascending").click()
                expect(members.first).to_have_attribute("data-tree-path", "Archive")
                response.unlink()
                second_rejection.rmdir()
                expect(disclosure).to_have_accessible_name("Rejected (1)")
                # Clearing the marker moves Archive back to its normal sort position.
                (archive / "decision.txt").write_text("Pending", encoding="utf-8")
                expect(group).to_have_count(0)
                expect(page.locator('ul.tree > li > [data-tree-path="Archive"]')).to_be_visible()
                assert not (Path(root) / "Rejected").exists()
                expect(page.locator('[data-tree-path="Company"] .tree-icon')).not_to_have_attribute("data-rejection", "true")
                verify_startup(page)
                verify_resize(page)
                verify_company_upload(page, Path(root))
                page.close()
                page = browser.new_page()
                page.goto(url)
                expect(page.get_by_role("link", name=root, exact=True)).to_be_visible()
                verify_file_events(page, Path(root))
                page.get_by_role("searchbox").fill("")
                page.locator('[data-tree-path="Company"]').click()
                first = page.locator('[data-tree-path="Company/Other"]')
                first.click()
                nested = page.locator('[data-tree-path="Company/Interview"]')
                nested.click()
                expect(first).to_have_attribute("aria-expanded", "false")
                page.get_by_label("Choose files for Company/Interview", exact=True).set_input_files(
                    {"name": "nested.txt", "mimeType": "text/plain", "buffer": b"nested"})
                expect(page.get_by_text("Added 1 of 1 files.")).to_be_visible()
                assert (Path(root) / "Company/Interview/nested.txt").read_bytes() == b"nested"
                company = page.locator('[data-tree-path="Company"]')
                company.click()
                nested = page.locator('[data-tree-path="Company/Interview"]')
                if nested.get_attribute("aria-expanded") == "false":
                    nested.click()
                original = Path(root) / "Company" / "move-me.txt"
                original.write_text("move fixture")
                parent_file = page.locator('[data-tree-path="Company/move-me.txt"]')
                child_file = page.locator('[data-tree-path="Company/Interview/move-me.txt"]')
                page.evaluate("""() => document.addEventListener("dragstart", event => {
                    window.exportedFile = event.dataTransfer.getData("DownloadURL");
                }, {once: true})""")
                parent_file.drag_to(nested)
                expect(child_file).to_be_visible()
                child_file.drag_to(company)
                expect(parent_file).to_be_visible()
                assert original.read_text() == "move fixture"
                mime, name, url = page.evaluate("window.exportedFile").split(":", 2)
                assert (mime, name) == ("application/octet-stream", "move-me.txt")
                download = page.request.get(url)
                assert download.ok and download.body() == b"move fixture"
                assert "attachment;" in download.headers["content-disposition"]
                nested.click()
                verify_tree_actions(page, Path(root))
                verify_folder_focus_after_reorder(page, Path(root))
                browser.close()
        finally:
            app.terminate()
            app.wait(timeout=15)


if __name__ == "__main__":
    main()