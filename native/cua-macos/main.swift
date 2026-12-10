import Foundation
import AppKit
import ApplicationServices
import CoreGraphics
import ImageIO

// 斗拱桌面端 macOS 原生 Computer Use 辅助应用（DougongComputerUse.app）
// 协议：stdin / stdout 逐行 NDJSON JSON-RPC 2.0
// 支持方法：
// - check_permissions
// - open_privacy_settings { pane: "accessibility" | "screen_recording" }
// - list_apps
// - list_windows { bundleId?, pid? }
// - activate_app { bundleId?, pid? }
// - accessibility_tree { bundleId?, pid?, maxDepth?, maxElements? }
// - screenshot { windowId, outputPath }
// - click { windowId, x?, y?, elementId?, button?, count? }
// - mouse_move { windowId, x, y }
// - scroll { windowId, x?, y?, deltaX?, deltaY? }
// - type_text { windowId, text }
// - press_key { windowId, key, modifiers? }

struct SnapshotElement {
    let element: AXUIElement
    let frame: CGRect
    let role: String
    let title: String
}

var elementSnapshots: [String: SnapshotElement] = [:]
var nextElementSeq: Int = 1

func writeJsonLine(_ obj: [String: Any]) {
    if let data = try? JSONSerialization.data(withJSONObject: obj, options: []),
       let line = String(data: data, encoding: .utf8) {
        FileHandle.standardOutput.write((line + "\n").data(using: .utf8)!)
    }
}

func respondOk(_ id: Any, _ result: [String: Any]) {
    writeJsonLine(["jsonrpc": "2.0", "id": id, "result": result])
}

func respondErr(_ id: Any, _ code: Int, _ message: String) {
    writeJsonLine(["jsonrpc": "2.0", "id": id, "error": ["code": code, "message": message]])
}

func checkPermissions() -> [String: Any] {
    let axTrusted = AXIsProcessTrusted()
    let screenTrusted = CGPreflightScreenCaptureAccess()
    return [
        "ok": true,
        "platform": "macos",
        "accessibility": axTrusted,
        "screenRecording": screenTrusted,
        "bundleId": Bundle.main.bundleIdentifier ?? "ai.dougong.desktop.computer-use",
        "bundlePath": Bundle.main.bundlePath
    ]
}

func openPrivacySettings(_ params: [String: Any]) -> [String: Any] {
    let pane = (params["pane"] as? String ?? "accessibility").lowercased()
    let urlString = pane == "screen_recording"
        ? "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture"
        : "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
    if let url = URL(string: urlString) {
        let opened = NSWorkspace.shared.open(url)
        return ["ok": opened, "pane": pane, "url": urlString]
    }
    return ["ok": false, "error": "无法构造系统设置 URL"]
}

func listApps() -> [String: Any] {
    let apps = NSWorkspace.shared.runningApplications
        .filter { $0.activationPolicy == .regular }
        .map { app -> [String: Any] in
            [
                "pid": Int(app.processIdentifier),
                "name": app.localizedName ?? "",
                "bundleId": app.bundleIdentifier ?? "",
                "isActive": app.isActive
            ]
        }
    return ["ok": true, "apps": apps]
}

func resolveApp(_ params: [String: Any]) -> NSRunningApplication? {
    if let pidNum = params["pid"] as? Int {
        return NSRunningApplication(processIdentifier: pid_t(pidNum))
    }
    if let bundleId = params["bundleId"] as? String, !bundleId.isEmpty {
        return NSWorkspace.shared.runningApplications.first {
            ($0.bundleIdentifier ?? "").caseInsensitiveCompare(bundleId) == .orderedSame
        }
    }
    if let appName = params["app"] as? String, !appName.isEmpty {
        return NSWorkspace.shared.runningApplications.first {
            ($0.bundleIdentifier ?? "").caseInsensitiveCompare(appName) == .orderedSame
            || ($0.localizedName ?? "").caseInsensitiveCompare(appName) == .orderedSame
        }
    }
    return nil
}

func getWindowInfo(windowId: Int) -> [String: Any]? {
    let opts: CGWindowListOption = [.optionIncludingWindow]
    guard let list = CGWindowListCopyWindowInfo(opts, CGWindowID(windowId)) as? [[String: Any]] else {
        return nil
    }
    return list.first
}

func windowFrameFromInfo(_ info: [String: Any]) -> CGRect? {
    guard let boundsDict = info[kCGWindowBounds as String] as? NSDictionary else { return nil }
    var rect = CGRect.zero
    guard CGRectMakeWithDictionaryRepresentation(boundsDict, &rect) else { return nil }
    return rect
}

func listWindows(_ params: [String: Any]) -> [String: Any] {
    let targetApp = resolveApp(params)
    let targetPid = targetApp.map { Int($0.processIdentifier) } ?? (params["pid"] as? Int)

    let opts: CGWindowListOption = [.optionOnScreenOnly, .excludeDesktopElements]
    guard let raw = CGWindowListCopyWindowInfo(opts, kCGNullWindowID) as? [[String: Any]] else {
        return ["ok": true, "windows": []]
    }

    var windows: [[String: Any]] = []
    for info in raw {
        let ownerPid = info[kCGWindowOwnerPID as String] as? Int ?? -1
        if let wantPid = targetPid, ownerPid != wantPid { continue }
        let layer = info[kCGWindowLayer as String] as? Int ?? 0
        if layer != 0 { continue }
        guard let rect = windowFrameFromInfo(info), rect.width >= 20, rect.height >= 20 else { continue }
        let wid = info[kCGWindowNumber as String] as? Int ?? 0
        let title = info[kCGWindowName as String] as? String ?? ""
        let ownerName = info[kCGWindowOwnerName as String] as? String ?? ""
        windows.append([
            "windowId": wid,
            "pid": ownerPid,
            "ownerName": ownerName,
            "title": title,
            "x": Int(rect.origin.x),
            "y": Int(rect.origin.y),
            "width": Int(rect.width),
            "height": Int(rect.height)
        ])
    }

    return ["ok": true, "windows": windows]
}

func activateApp(_ params: [String: Any]) -> [String: Any] {
    guard let app = resolveApp(params) else {
        return ["ok": false, "error": "未找到目标运行中应用。"]
    }
    let ok = app.activate(options: [])
    return [
        "ok": ok,
        "pid": Int(app.processIdentifier),
        "bundleId": app.bundleIdentifier ?? "",
        "name": app.localizedName ?? ""
    ]
}

func axStringAttr(_ el: AXUIElement, _ attr: String) -> String {
    var val: CFTypeRef?
    let err = AXUIElementCopyAttributeValue(el, attr as CFString, &val)
    guard err == .success, let v = val else { return "" }
    if let s = v as? String { return s }
    if let n = v as? NSNumber { return n.stringValue }
    return ""
}

func axFrame(_ el: AXUIElement) -> CGRect {
    var posVal: CFTypeRef?
    var sizeVal: CFTypeRef?
    var pos = CGPoint.zero
    var size = CGSize.zero
    if AXUIElementCopyAttributeValue(el, kAXPositionAttribute as CFString, &posVal) == .success,
       let pv = posVal, CFGetTypeID(pv) == AXValueGetTypeID() {
        AXValueGetValue(pv as! AXValue, .cgPoint, &pos)
    }
    if AXUIElementCopyAttributeValue(el, kAXSizeAttribute as CFString, &sizeVal) == .success,
       let sv = sizeVal, CFGetTypeID(sv) == AXValueGetTypeID() {
        AXValueGetValue(sv as! AXValue, .cgSize, &size)
    }
    return CGRect(origin: pos, size: size)
}

func accessibilityTree(_ params: [String: Any]) -> [String: Any] {
    guard AXIsProcessTrusted() else {
        return ["ok": false, "code": "accessibility-denied", "error": "尚未授予 DougongComputerUse.app 辅助功能（Accessibility）权限。"]
    }
    guard let app = resolveApp(params) else {
        return ["ok": false, "error": "未找到目标应用，请先通过 list_apps 确认 bundleId 或 pid。"]
    }

    let maxDepth = max(1, min(8, params["maxDepth"] as? Int ?? 4))
    let maxElements = max(10, min(300, params["maxElements"] as? Int ?? 120))

    // 每次新快照作废旧元素 ID（对齐 DSH 语义）
    elementSnapshots.removeAll()
    nextElementSeq = 1
    var elements: [[String: Any]] = []

    func walk(_ el: AXUIElement, _ depth: Int) {
        if elements.count >= maxElements || depth > maxDepth { return }
        let role = axStringAttr(el, kAXRoleAttribute)
        let title = axStringAttr(el, kAXTitleAttribute)
        let desc = axStringAttr(el, kAXDescriptionAttribute)
        let val = axStringAttr(el, kAXValueAttribute)
        let frame = axFrame(el)

        let id = "el-\(nextElementSeq)"
        nextElementSeq += 1
        elementSnapshots[id] = SnapshotElement(element: el, frame: frame, role: role, title: title)

        var node: [String: Any] = [
            "elementId": id,
            "depth": depth,
            "role": role,
            "x": Int(frame.origin.x),
            "y": Int(frame.origin.y),
            "width": Int(frame.width),
            "height": Int(frame.height)
        ]
        if !title.isEmpty { node["title"] = String(title.prefix(120)) }
        if !desc.isEmpty { node["description"] = String(desc.prefix(120)) }
        if !val.isEmpty { node["value"] = String(val.prefix(120)) }
        elements.append(node)

        if depth < maxDepth {
            var childrenVal: CFTypeRef?
            if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &childrenVal) == .success,
               let children = childrenVal as? [AXUIElement] {
                for child in children {
                    if elements.count >= maxElements { break }
                    walk(child, depth + 1)
                }
            }
        }
    }

    let appEl = AXUIElementCreateApplication(app.processIdentifier)
    walk(appEl, 0)

    return [
        "ok": true,
        "pid": Int(app.processIdentifier),
        "bundleId": app.bundleIdentifier ?? "",
        "count": elements.count,
        "elements": elements
    ]
}

func captureWindowScreenshot(_ params: [String: Any]) -> [String: Any] {
    guard CGPreflightScreenCaptureAccess() else {
        return ["ok": false, "code": "screen-recording-denied", "error": "尚未授予 DougongComputerUse.app 屏幕录制（Screen Recording）权限。"]
    }
    guard let windowId = params["windowId"] as? Int, windowId > 0 else {
        return ["ok": false, "error": "screenshot 必须指定有效的 windowId。"]
    }
    guard let info = getWindowInfo(windowId: windowId), let rect = windowFrameFromInfo(info) else {
        return ["ok": false, "error": "目标窗口 \(windowId) 不存在或已关闭。"]
    }
    guard let outputPath = params["outputPath"] as? String, !outputPath.isEmpty else {
        return ["ok": false, "error": "screenshot 缺少 outputPath 参数。"]
    }

    let proc = Process()
    proc.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
    proc.arguments = ["-l", "\(windowId)", "-x", "-o", outputPath]
    do {
        try proc.run()
        proc.waitUntilExit()
    } catch {
        return ["ok": false, "error": "执行 screencapture 失败：\(error.localizedDescription)"]
    }
    guard proc.terminationStatus == 0, FileManager.default.fileExists(atPath: outputPath) else {
        return ["ok": false, "error": "窗口截图失败（exit=\(proc.terminationStatus)），请确认屏幕录制权限已生效。"]
    }

    var pixelWidth = Int(rect.width)
    var pixelHeight = Int(rect.height)
    if let src = CGImageSourceCreateWithURL(URL(fileURLWithPath: outputPath) as CFURL, nil),
       let props = CGImageSourceCopyPropertiesAtIndex(src, 0, nil) as? [CFString: Any] {
        pixelWidth = props[kCGImagePropertyPixelWidth] as? Int ?? pixelWidth
        pixelHeight = props[kCGImagePropertyPixelHeight] as? Int ?? pixelHeight
    }

    return [
        "ok": true,
        "windowId": windowId,
        "path": outputPath,
        "mimeType": "image/png",
        "logicalWidth": Int(rect.width),
        "logicalHeight": Int(rect.height),
        "pixelWidth": pixelWidth,
        "pixelHeight": pixelHeight,
        "scale": rect.width > 0 ? Double(pixelWidth) / Double(rect.width) : 1.0
    ]
}

func resolvePoint(_ params: [String: Any]) -> (CGPoint?, String?) {
    if let elementId = params["elementId"] as? String, !elementId.isEmpty {
        guard let snap = elementSnapshots[elementId] else {
            return (nil, "元素 ID '\(elementId)' 已失效或不存在，请重新调用 accessibility_tree。")
        }
        let center = CGPoint(x: snap.frame.midX, y: snap.frame.midY)
        return (center, nil)
    }

    guard let windowId = params["windowId"] as? Int, windowId > 0 else {
        return (nil, "坐标操作必须指定有效的 windowId。")
    }
    guard let info = getWindowInfo(windowId: windowId), let rect = windowFrameFromInfo(info) else {
        return (nil, "目标窗口 \(windowId) 不存在或已关闭。")
    }
    let rx = (params["x"] as? Double) ?? Double(params["x"] as? Int ?? Int(rect.width / 2))
    let ry = (params["y"] as? Double) ?? Double(params["y"] as? Int ?? Int(rect.height / 2))
    if rx < 0 || ry < 0 || rx > rect.width || ry > rect.height {
        return (nil, "坐标 (\(Int(rx)), \(Int(ry))) 超出窗口边界 \(Int(rect.width))x\(Int(rect.height))。")
    }
    return (CGPoint(x: rect.origin.x + rx, y: rect.origin.y + ry), nil)
}

func performClick(_ params: [String: Any]) -> [String: Any] {
    guard AXIsProcessTrusted() else {
        return ["ok": false, "code": "accessibility-denied", "error": "尚未授予辅助功能权限，无法派发点击。"]
    }
    let (ptOpt, err) = resolvePoint(params)
    guard let pt = ptOpt else { return ["ok": false, "error": err ?? "无法定位点击坐标。"] }

    let button = (params["button"] as? String ?? "left").lowercased()
    let count = max(1, min(3, params["count"] as? Int ?? 1))
    let isRight = button == "right"
    let downType: CGEventType = isRight ? .rightMouseDown : .leftMouseDown
    let upType: CGEventType = isRight ? .rightMouseUp : .leftMouseUp
    let cgBtn: CGMouseButton = isRight ? .right : .left

    for c in 1...count {
        if let down = CGEvent(mouseEventSource: nil, mouseType: downType, mouseCursorPosition: pt, mouseButton: cgBtn),
           let up = CGEvent(mouseEventSource: nil, mouseType: upType, mouseCursorPosition: pt, mouseButton: cgBtn) {
            down.setIntegerValueField(.mouseEventClickState, value: Int64(c))
            up.setIntegerValueField(.mouseEventClickState, value: Int64(c))
            down.post(tap: .cghidEventTap)
            up.post(tap: .cghidEventTap)
        }
    }
    return ["ok": true, "dispatched": true, "x": Int(pt.x), "y": Int(pt.y), "button": button, "count": count]
}

func performMouseMove(_ params: [String: Any]) -> [String: Any] {
    guard AXIsProcessTrusted() else {
        return ["ok": false, "code": "accessibility-denied", "error": "尚未授予辅助功能权限。"]
    }
    let (ptOpt, err) = resolvePoint(params)
    guard let pt = ptOpt else { return ["ok": false, "error": err ?? "无法定位坐标。"] }
    if let ev = CGEvent(mouseEventSource: nil, mouseType: .mouseMoved, mouseCursorPosition: pt, mouseButton: .left) {
        ev.post(tap: .cghidEventTap)
    }
    return ["ok": true, "dispatched": true, "x": Int(pt.x), "y": Int(pt.y)]
}

func performScroll(_ params: [String: Any]) -> [String: Any] {
    guard AXIsProcessTrusted() else {
        return ["ok": false, "code": "accessibility-denied", "error": "尚未授予辅助功能权限。"]
    }
    let (ptOpt, err) = resolvePoint(params)
    guard let pt = ptOpt else { return ["ok": false, "error": err ?? "无法定位滚动坐标。"] }
    let dx = Int32(params["deltaX"] as? Int ?? 0)
    let dy = Int32(params["deltaY"] as? Int ?? -120)
    if let move = CGEvent(mouseEventSource: nil, mouseType: .mouseMoved, mouseCursorPosition: pt, mouseButton: .left) {
        move.post(tap: .cghidEventTap)
    }
    if let scroll = CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 2, wheel1: dy, wheel2: dx, wheel3: 0) {
        scroll.post(tap: .cghidEventTap)
    }
    return ["ok": true, "dispatched": true, "deltaX": Int(dx), "deltaY": Int(dy)]
}

func performTypeText(_ params: [String: Any]) -> [String: Any] {
    guard AXIsProcessTrusted() else {
        return ["ok": false, "code": "accessibility-denied", "error": "尚未授予辅助功能权限。"]
    }
    guard let text = params["text"] as? String, !text.isEmpty else {
        return ["ok": false, "error": "type_text 必须提供非空 text。"]
    }
    if let wid = params["windowId"] as? Int, wid > 0, getWindowInfo(windowId: wid) == nil {
        return ["ok": false, "error": "目标窗口 \(wid) 不存在或已关闭。"]
    }
    for scalar in text.utf16 {
        var ch = scalar
        if let down = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: true),
           let up = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: false) {
            down.keyboardSetUnicodeString(stringLength: 1, unicodeString: &ch)
            up.keyboardSetUnicodeString(stringLength: 1, unicodeString: &ch)
            down.post(tap: .cghidEventTap)
            up.post(tap: .cghidEventTap)
        }
    }
    return ["ok": true, "dispatched": true, "length": text.count]
}

func keyCodeFor(_ key: String) -> CGKeyCode? {
    let map: [String: CGKeyCode] = [
        "a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7, "c": 8, "v": 9,
        "b": 11, "q": 12, "w": 13, "e": 14, "r": 15, "y": 16, "t": 17, "1": 18, "2": 19,
        "3": 20, "4": 21, "6": 22, "5": 23, "=": 24, "9": 25, "7": 26, "-": 27, "8": 28,
        "0": 29, "]": 30, "o": 31, "u": 32, "[": 33, "i": 34, "p": 35, "return": 36, "enter": 36,
        "l": 37, "j": 38, "'": 39, "k": 40, ";": 41, "\\": 42, ",": 43, "/": 44, "n": 45,
        "m": 46, ".": 47, "tab": 48, "space": 49, "`": 50, "delete": 51, "backspace": 51,
        "escape": 53, "esc": 53, "left": 123, "right": 124, "down": 125, "up": 126
    ]
    return map[key.lowercased()]
}

func performPressKey(_ params: [String: Any]) -> [String: Any] {
    guard AXIsProcessTrusted() else {
        return ["ok": false, "code": "accessibility-denied", "error": "尚未授予辅助功能权限。"]
    }
    guard let key = params["key"] as? String, let code = keyCodeFor(key) else {
        return ["ok": false, "error": "不支持的按键：\(params["key"] ?? "")"]
    }
    var flags: CGEventFlags = []
    for mod in (params["modifiers"] as? [String] ?? []) {
        switch mod.lowercased() {
        case "cmd", "command", "meta": flags.insert(.maskCommand)
        case "shift": flags.insert(.maskShift)
        case "alt", "option": flags.insert(.maskAlternate)
        case "ctrl", "control": flags.insert(.maskControl)
        default: break
        }
    }
    if let down = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: true),
       let up = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: false) {
        down.flags = flags
        up.flags = flags
        down.post(tap: .cghidEventTap)
        up.post(tap: .cghidEventTap)
    }
    return ["ok": true, "dispatched": true, "key": key]
}

// 命令行单次探测模式（--status）
if CommandLine.arguments.contains("--status") {
    writeJsonLine(checkPermissions())
    exit(0)
}

// 常驻 NDJSON JSON-RPC 2.0 伺服循环
while let line = readLine(strippingNewline: true) {
    let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
    if trimmed.isEmpty { continue }
    guard let data = trimmed.data(using: .utf8),
          let req = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
        continue
    }
    let id: Any = req["id"] ?? 0
    let method = req["method"] as? String ?? ""
    let params = req["params"] as? [String: Any] ?? [:]

    switch method {
    case "check_permissions": respondOk(id, checkPermissions())
    case "open_privacy_settings": respondOk(id, openPrivacySettings(params))
    case "list_apps": respondOk(id, listApps())
    case "list_windows": respondOk(id, listWindows(params))
    case "activate_app": respondOk(id, activateApp(params))
    case "accessibility_tree": respondOk(id, accessibilityTree(params))
    case "screenshot": respondOk(id, captureWindowScreenshot(params))
    case "click": respondOk(id, performClick(params))
    case "mouse_move": respondOk(id, performMouseMove(params))
    case "scroll": respondOk(id, performScroll(params))
    case "type_text": respondOk(id, performTypeText(params))
    case "press_key": respondOk(id, performPressKey(params))
    case "ping": respondOk(id, ["ok": true, "pong": true])
    default: respondErr(id, -32601, "未知方法：\(method)")
    }
}
