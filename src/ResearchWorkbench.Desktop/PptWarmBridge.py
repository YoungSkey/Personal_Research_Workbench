"""Private local LibreOffice slideshow bridge; stdin/stdout JSON, not a web service."""
import ctypes
import json
import os
import pathlib
import posixpath
import socket
import subprocess
import sys
import time
import uno
import zipfile
import xml.etree.ElementTree as ET
from com.sun.star.beans import PropertyValue


def prop(name, value):
    p = PropertyValue()
    p.Name, p.Value = name, value
    return p


def url(path):
    return uno.systemPathToFileUrl(str(path))


def send(data):
    print(json.dumps(data, ensure_ascii=True), flush=True)


def stage(name):
    print("RWB_STAGE " + name, file=sys.stderr, flush=True)


def pptx_notes(source, index):
    """Read only the note text belonging to the ordered slide, without following external references."""
    if source.suffix.lower() != ".pptx":
        return ""
    ns = {"p": "http://schemas.openxmlformats.org/presentationml/2006/main",
          "a": "http://schemas.openxmlformats.org/drawingml/2006/main",
          "r": "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
          "rel": "http://schemas.openxmlformats.org/package/2006/relationships"}
    try:
        with zipfile.ZipFile(source) as package:
            def xml(name):
                info = package.getinfo(name)
                if info.file_size > 2_000_000:
                    raise ValueError("Oversized XML")
                return ET.fromstring(package.read(info))

            def target(part, relation_id=None, relation_type=None):
                folder, name = posixpath.split(part)
                rel_path = posixpath.join(folder, "_rels", name + ".rels")
                for rel in xml(rel_path).findall("rel:Relationship", ns):
                    if rel.get("TargetMode", "").lower() == "external":
                        continue
                    if relation_id is not None and rel.get("Id") != relation_id:
                        continue
                    if relation_type is not None and not rel.get("Type", "").endswith("/" + relation_type):
                        continue
                    value = rel.get("Target", "")
                    path = posixpath.normpath(value.lstrip("/") if value.startswith("/") else posixpath.join(folder, value))
                    if path.startswith("ppt/") and "\\" not in path and ":" not in path:
                        return path
                return ""

            slides = xml("ppt/presentation.xml").findall("p:sldIdLst/p:sldId", ns)
            if not 0 <= index < len(slides):
                return ""
            rid = slides[index].get("{" + ns["r"] + "}id")
            slide = target("ppt/presentation.xml", relation_id=rid, relation_type="slide")
            note = target(slide, relation_type="notesSlide") if slide else ""
            if not note:
                return ""
            result = []
            for shape in xml(note).findall(".//p:sp", ns):
                placeholder = shape.find("p:nvSpPr/p:nvPr/p:ph", ns)
                if placeholder is None or placeholder.get("type") != "body":
                    continue
                for paragraph in shape.findall("p:txBody/a:p", ns):
                    result.append("".join(t.text or "" for t in paragraph.findall(".//a:t", ns)))
            return "\n".join(result)[:12000]
    except (OSError, KeyError, ET.ParseError, ValueError, zipfile.BadZipFile):
        return ""


def main():
    root = pathlib.Path(sys.argv[1])
    profile = root / "profile"
    (profile / "user").mkdir(parents=True)
    (profile / "user" / "registrymodifications.xcu").write_text("""<?xml version="1.0" encoding="UTF-8"?>
<oor:items xmlns:oor="http://openoffice.org/2001/registry">
 <item oor:path="/org.openoffice.Office.Jobs/Jobs/org.openoffice.Office.Jobs:Job['UpdateCheck']/Arguments"><prop oor:name="AutoCheckEnabled" oor:op="fuse"><value>false</value></prop></item>
 <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>3</value></prop></item>
 <item oor:path="/org.openoffice.Inet/Settings"><prop oor:name="ooInetProxyType" oor:op="fuse"><value>2</value></prop><prop oor:name="ooInetHTTPProxyName" oor:op="fuse"><value>127.0.0.1</value></prop><prop oor:name="ooInetHTTPProxyPort" oor:op="fuse"><value>9</value></prop><prop oor:name="ooInetHTTPSProxyName" oor:op="fuse"><value>127.0.0.1</value></prop><prop oor:name="ooInetHTTPSProxyPort" oor:op="fuse"><value>9</value></prop><prop oor:name="ooInetNoProxy" oor:op="fuse"><value></value></prop></item>
</oor:items>""", encoding="utf-8")
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    user32.GetParent.argtypes = [ctypes.c_void_p]
    user32.GetParent.restype = ctypes.c_void_p
    user32.IsWindow.argtypes = [ctypes.c_void_p]
    with socket.socket() as reserve:
        reserve.bind(("127.0.0.1", 0))
        port = reserve.getsockname()[1]
    endpoint = "socket,host=127.0.0.1,port=" + str(port)
    program = pathlib.Path(sys.executable).parent
    process = None
    desktop = peer = doc = pres = ctrl = keeper = frame = None
    try:
        with open(root / "engine.log", "wb") as log:
            args = [str(program / "soffice.com"), "-env:UserInstallation=" + url(profile),
                "--nologo", "--nodefault", "--norestore", "--nofirststartwizard",
                "--accept=" + endpoint + ";urp;StarOffice.ServiceManager"]
            process = subprocess.Popen(args, cwd=str(root),
                stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW)
            stage("engine-started")
            context0 = uno.getComponentContext()
            resolver = context0.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", context0)
            context = None
            for _ in range(450):
                try:
                    context = resolver.resolve("uno:" + endpoint + ";urp;StarOffice.ComponentContext")
                    break
                except Exception:
                    if process.poll() is not None:
                        break
                    time.sleep(.2)
            if context is None:
                raise RuntimeError("Presentation engine unavailable")
            stage("uno-connected")
            manager = context.ServiceManager
            desktop = manager.createInstanceWithContext("com.sun.star.frame.Desktop", context)
            options = (
                prop("ReadOnly", True), prop("MacroExecutionMode", 0), prop("UpdateDocMode", 0),
                prop("Silent", True))
            source = pages = None
            count = 0
            note_cache = {}

            def state():
                running = bool(ctrl and ctrl.isRunning())
                return {"ok": True, "running": running, "count": count,
                        "page": int(ctrl.getCurrentSlideIndex()) + 1 if running else 0,
                        "paused": bool(ctrl.isPaused()) if running else False}

            def unload():
                nonlocal peer, doc, pres, ctrl, frame, source, pages, count, keeper
                stage("unload-start")
                if pres is not None and ctrl is not None and ctrl.isRunning():
                    pres.end()
                ctrl = pres = pages = None
                # Keep a blank hidden document, not a user's presentation, alive
                # after closing the last presentation. Defer it until needed.
                if keeper is None:
                    keeper = desktop.loadComponentFromURL("private:factory/simpress", "_blank", 0,
                        options + (prop("Hidden", True),))
                    if keeper is None:
                        raise RuntimeError("Could not keep presentation service")
                if doc is not None:
                    doc.close(True)
                    doc = None
                    stage("document-closed")
                if frame is not None:
                    try:
                        frame.dispose()
                    except Exception:
                        pass
                    frame = None
                if peer is not None:
                    try:
                        peer.dispose()
                    except Exception:
                        pass
                    peer = None
                source = None
                count = 0
                note_cache.clear()
                # Scratch directory is exclusive to the process. Only remove
                # fixed render names, not any user-derived path.
                for png in root.glob("slide-*.png"):
                    if png.name[6:-4].isdigit():
                        png.unlink(missing_ok=True)
                stage("unload-ready")

            def open_deck(request):
                nonlocal peer, doc, pres, ctrl, frame, source, pages, count
                if doc is not None:
                    raise RuntimeError("Previous document not released")
                name = request["file"]
                if not isinstance(name, str) or not name.startswith("presentation-") or pathlib.Path(name).name != name:
                    raise RuntimeError("Invalid local snapshot")
                stem, dot, ext = name.partition(".")
                if not dot or ext not in ("ppt", "pptx") or len(stem) != 45 or any(c not in "0123456789abcdef" for c in stem[13:]):
                    raise RuntimeError("Invalid local snapshot name")
                source = root / name
                if not source.is_file():
                    raise RuntimeError("Snapshot absent")
                host = int(request["host"])
                width, height = max(1, int(request["width"])), max(1, int(request["height"]))
                if host == 0:
                    doc = desktop.loadComponentFromURL(url(source), "_blank", 0, options + (prop("Hidden", True),))
                else:
                    if not user32.IsWindow(host):
                        raise RuntimeError("Invalid host")
                    stage("native-host")
                    toolkit = manager.createInstanceWithContext("com.sun.star.awt.Toolkit", context)
                    win32 = uno.getConstantByName("com.sun.star.lang.SystemDependent.SYSTEM_WIN32")
                    peer = toolkit.createSystemChild(uno.Any("hyper", host), uno.ByteSequence(b""), win32)
                    if peer is None or user32.GetParent(int(peer.getWindowHandle(uno.ByteSequence(b""), win32))) != host:
                        raise RuntimeError("Cannot embed slideshow")
                    peer.setPosSize(0, 0, width, height, 15)
                    peer.setVisible(True)
                    frame = manager.createInstanceWithContext("com.sun.star.frame.Frame", context)
                    frame.initialize(peer)
                    desktop.getFrames().append(frame)
                    frame.setName("RwbSlideHost")
                    doc = frame.loadComponentFromURL(url(source), "_self", 0, options)
                    frame.LayoutManager.setVisible(False)
                if doc is None or not doc.isReadonly() or not doc.supportsService("com.sun.star.presentation.PresentationDocument"):
                    raise RuntimeError("Unrecognized presentation")
                stage("document-loaded")
                pages = doc.getDrawPages()
                count = pages.getCount()
                if count < 1 or count > 100000:
                    raise RuntimeError("Invalid slide count")
                if host != 0:
                    pres = doc.getPresentation()
                    pres.IsFullScreen = False
                    pres.AllowAnimations = True
                    pres.IsAutomatic = False
                    pres.start()
                    for _ in range(60):
                        ctrl = pres.getController()
                        if ctrl is not None and ctrl.isRunning():
                            break
                        time.sleep(.1)
                    if ctrl is None or not ctrl.isRunning() or ctrl.isFullScreen():
                        raise RuntimeError("Slideshow could not start")
                    start_page = int(request.get("page", 1))
                    if 1 < start_page <= count:
                        ctrl.gotoSlideIndex(start_page - 1)
                stage("slide-ready")

            def previews(index):
                page = pages.getByIndex(index)
                dest = root / ("slide-%d.png" % (index + 1))
                if not dest.exists():
                    exporter = manager.createInstanceWithContext("com.sun.star.drawing.GraphicExportFilter", context)
                    exporter.setSourceDocument(page)
                    # Static slide appearance, not the live animation state.
                    h = max(1, round(480 * page.Height / page.Width))
                    exporter.filter((prop("URL", url(dest)), prop("MediaType", "image/png"),
                        prop("FilterData", uno.Any("[]com.sun.star.beans.PropertyValue",
                            (prop("PixelWidth", 480), prop("PixelHeight", min(h, 1000)))))))
                notes = []
                try:
                    note_page = page.getNotesPage()
                    for j in range(note_page.getCount()):
                        shape = note_page.getByIndex(j)
                        if (shape.supportsService("com.sun.star.presentation.NotesShape") or
                                shape.getShapeType() == "com.sun.star.presentation.NotesShape"):
                            notes.append(shape.String)
                except Exception:
                    pass
                text = "\n".join(notes).strip()[:12000]
                if not text:
                    text = pptx_notes(source, index)
                return {"preview": dest.name if dest.is_file() else "", "notes": text}

            stage("warm-ready")
            send({"ok": True, "ready": True})
            for line in sys.stdin:
                try:
                    request = json.loads(line)
                    command = request["command"]
                    if command == "close":
                        send({"ok": True})
                        break
                    if command == "open":
                        open_deck(request)
                    elif command == "unload":
                        unload()
                        send({"ok": True, "ready": True})
                        continue
                    elif command == "resize":
                        peer.setPosSize(0, 0, max(1, int(request["width"])), max(1, int(request["height"])), 15)
                    elif command == "next":
                        ctrl.gotoNextEffect()
                    elif command == "previous":
                        ctrl.gotoPreviousEffect()
                    elif command == "jump":
                        index = int(request["page"]) - 1
                        if 0 <= index < count:
                            ctrl.gotoSlideIndex(index)
                    elif command == "black":
                        if ctrl.isPaused():
                            ctrl.resume()
                        else:
                            ctrl.blankScreen(0)
                    elif command == "pen":
                        ctrl.UsePen = bool(request["enabled"])
                    elif command == "erase":
                        ctrl.setEraseAllInk(True)
                    elif command == "preview":
                        index = int(request["page"]) - 1
                        result = {"ok": True}
                        if 0 <= index < count:
                            try:
                                if index not in note_cache:
                                    note_cache[index] = previews(index)
                                result.update(note_cache[index])
                            except Exception:
                                result.update({"preview": "", "notes": ""})
                        send(result)
                        continue
                    elif command != "state":
                        raise ValueError("Unknown command")
                    send(state())
                except Exception:
                    stage("command-failed")
                    send({"ok": False, "error": "Presentation command failed"})
    finally:
        if pres:
            try:
                pres.end()
            except Exception:
                pass
        if doc:
            try:
                doc.close(True)
            except Exception:
                pass
        if peer:
            try:
                peer.dispose()
            except Exception:
                pass
        if keeper:
            try:
                keeper.close(True)
            except Exception:
                pass
        if desktop:
            try:
                desktop.terminate()
            except Exception:
                pass
        if process:
            try:
                process.wait(timeout=6)
            except subprocess.TimeoutExpired:
                process.terminate()


if __name__ == "__main__":
    try:
        main()
    except Exception:
        send({"ok": False, "error": "Presentation could not be opened"})
        sys.exit(1)
