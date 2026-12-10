import Foundation
import AVFoundation
import Speech

// 斗拱桌面端 macOS 原生语音辅助进程：
// 1) status                  -> 只读查询麦克风与系统语音识别权限状态
// 2) record <out.wav>        -> 用 AVAudioEngine 录制 16kHz 单声道 16-bit PCM WAV，stdout 实时输出电平 JSON，stdin 收到 stop 结束
// 3) transcribe <in.wav> [locale] -> 用 Apple SFSpeechRecognizer 转写 WAV（支持离线优先）

func emitJson(_ obj: [String: Any]) {
    if let data = try? JSONSerialization.data(withJSONObject: obj, options: []),
       let line = String(data: data, encoding: .utf8) {
        FileHandle.standardOutput.write((line + "\n").data(using: .utf8)!)
    }
}

func micAuthString(_ status: AVAuthorizationStatus) -> String {
    switch status {
    case .authorized: return "authorized"
    case .denied: return "denied"
    case .restricted: return "restricted"
    case .notDetermined: return "not-determined"
    @unknown default: return "unknown"
    }
}

func speechAuthString(_ status: SFSpeechRecognizerAuthorizationStatus) -> String {
    switch status {
    case .authorized: return "authorized"
    case .denied: return "denied"
    case .restricted: return "restricted"
    case .notDetermined: return "not-determined"
    @unknown default: return "unknown"
    }
}

func runStatus() {
    let mic = AVCaptureDevice.authorizationStatus(for: .audio)
    let speech = SFSpeechRecognizer.authorizationStatus()
    let zhAvail = SFSpeechRecognizer(locale: Locale(identifier: "zh-CN"))?.isAvailable ?? false
    let enAvail = SFSpeechRecognizer(locale: Locale(identifier: "en-US"))?.isAvailable ?? false
    emitJson([
        "ok": true,
        "micPermission": micAuthString(mic),
        "speechPermission": speechAuthString(speech),
        "zhAvailable": zhAvail,
        "enAvailable": enAvail
    ])
}

func ensureMicAccess() -> Bool {
    let status = AVCaptureDevice.authorizationStatus(for: .audio)
    if status == .authorized { return true }
    if status == .denied || status == .restricted { return false }
    let sem = DispatchSemaphore(value: 0)
    var granted = false
    AVCaptureDevice.requestAccess(for: .audio) { ok in
        granted = ok
        sem.signal()
    }
    sem.wait()
    return granted
}

func ensureSpeechAccess() -> Bool {
    let status = SFSpeechRecognizer.authorizationStatus()
    if status == .authorized { return true }
    if status == .denied || status == .restricted { return false }
    let sem = DispatchSemaphore(value: 0)
    var granted = false
    SFSpeechRecognizer.requestAuthorization { next in
        granted = (next == .authorized)
        sem.signal()
    }
    sem.wait()
    return granted
}

func writeWavHeader(to handle: FileHandle, dataBytes: UInt32, sampleRate: UInt32 = 16000, channels: UInt16 = 1, bitsPerSample: UInt16 = 16) {
    var header = Data()
    func appendLE<T: FixedWidthInteger>(_ v: T) {
        var le = v.littleEndian
        withUnsafeBytes(of: &le) { header.append(contentsOf: $0) }
    }
    let byteRate = sampleRate * UInt32(channels) * UInt32(bitsPerSample / 8)
    let blockAlign = channels * (bitsPerSample / 8)
    header.append("RIFF".data(using: .ascii)!)
    appendLE(UInt32(36) + dataBytes)
    header.append("WAVE".data(using: .ascii)!)
    header.append("fmt ".data(using: .ascii)!)
    appendLE(UInt32(16))
    appendLE(UInt16(1)) // PCM
    appendLE(channels)
    appendLE(sampleRate)
    appendLE(byteRate)
    appendLE(blockAlign)
    appendLE(bitsPerSample)
    header.append("data".data(using: .ascii)!)
    appendLE(dataBytes)
    try? handle.seek(toOffset: 0)
    handle.write(header)
}

func runRecord(outPath: String) {
    guard ensureMicAccess() else {
        emitJson(["type": "error", "code": "mic-denied", "error": "麦克风权限未授予，请在 macOS 系统设置 → 隐私与安全性 → 麦克风 中允许访问。"])
        exit(2)
    }

    let url = URL(fileURLWithPath: outPath)
    FileManager.default.createFile(atPath: outPath, contents: Data(count: 44))
    guard let fileHandle = try? FileHandle(forWritingTo: url) else {
        emitJson(["type": "error", "code": "io-error", "error": "无法创建录音文件：\(outPath)"])
        exit(3)
    }
    try? fileHandle.seek(toOffset: 44)

    let engine = AVAudioEngine()
    let inputNode = engine.inputNode
    let hwFormat = inputNode.outputFormat(forBus: 0)
    guard let targetFormat = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 16000, channels: 1, interleaved: true),
          let converter = AVAudioConverter(from: hwFormat, to: targetFormat) else {
        emitJson(["type": "error", "code": "format-error", "error": "无法初始化 16kHz PCM 音频转换器。"])
        exit(4)
    }

    let stateLock = NSLock()
    var totalPcmBytes: UInt32 = 0
    let startedAt = Date()
    var lastLevelAt = Date.distantPast
    var stopped = false

    inputNode.installTap(onBus: 0, bufferSize: 2048, format: hwFormat) { buffer, _ in
        let ratio = 16000.0 / max(hwFormat.sampleRate, 1.0)
        let outCap = AVAudioFrameCount(Double(buffer.frameLength) * ratio + 64)
        guard let converted = AVAudioPCMBuffer(pcmFormat: targetFormat, frameCapacity: outCap) else { return }

        var err: NSError?
        var provided = false
        converter.convert(to: converted, error: &err) { _, outStatus in
            if provided {
                outStatus.pointee = .noDataNow
                return nil
            }
            provided = true
            outStatus.pointee = .haveData
            return buffer
        }
        guard err == nil, converted.frameLength > 0, let ch = converted.int16ChannelData?[0] else { return }

        let sampleCount = Int(converted.frameLength)
        let byteCount = sampleCount * 2
        let pcmData = Data(bytes: ch, count: byteCount)

        var sumSq: Double = 0
        for i in 0..<sampleCount {
            let v = Double(ch[i]) / 32768.0
            sumSq += v * v
        }
        let rms = sqrt(sumSq / Double(max(sampleCount, 1)))

        stateLock.lock()
        if !stopped {
            fileHandle.write(pcmData)
            totalPcmBytes &+= UInt32(byteCount)
            let now = Date()
            if now.timeIntervalSince(lastLevelAt) >= 0.08 {
                lastLevelAt = now
                let elapsedMs = Int(now.timeIntervalSince(startedAt) * 1000)
                emitJson(["type": "level", "rms": min(1.0, rms * 3.2), "elapsedMs": elapsedMs])
            }
        }
        stateLock.unlock()
    }

    do {
        try engine.start()
    } catch {
        emitJson(["type": "error", "code": "engine-start", "error": "启动麦克风录音失败：\(error.localizedDescription)"])
        exit(5)
    }

    emitJson(["type": "started", "path": outPath])

    func finish() {
        stateLock.lock()
        if stopped {
            stateLock.unlock()
            return
        }
        stopped = true
        let finalBytes = totalPcmBytes
        stateLock.unlock()

        inputNode.removeTap(onBus: 0)
        engine.stop()
        writeWavHeader(to: fileHandle, dataBytes: finalBytes)
        try? fileHandle.close()
        let elapsedMs = Int(Date().timeIntervalSince(startedAt) * 1000)
        emitJson(["type": "stopped", "path": outPath, "bytes": Int(finalBytes) + 44, "elapsedMs": elapsedMs])
        exit(0)
    }

    signal(SIGINT, SIG_IGN)
    signal(SIGTERM, SIG_IGN)
    let sigInt = DispatchSource.makeSignalSource(signal: SIGINT, queue: .global())
    sigInt.setEventHandler { finish() }
    sigInt.resume()
    let sigTerm = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .global())
    sigTerm.setEventHandler { finish() }
    sigTerm.resume()

    DispatchQueue.global().async {
        while let line = readLine(strippingNewline: true) {
            let cmd = line.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            if cmd == "stop" || cmd == "quit" || cmd == "exit" {
                finish()
            }
        }
        finish()
    }

    dispatchMain()
}

func resolveLocale(_ hint: String?) -> Locale {
    let raw = (hint ?? "auto").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
    switch raw {
    case "zh", "zh-cn", "zh-hans": return Locale(identifier: "zh-CN")
    case "zh-tw", "zh-hant": return Locale(identifier: "zh-TW")
    case "yue": return Locale(identifier: "zh-HK")
    case "en", "en-us": return Locale(identifier: "en-US")
    case "ja", "ja-jp": return Locale(identifier: "ja-JP")
    case "ko", "ko-kr": return Locale(identifier: "ko-KR")
    default: return Locale(identifier: "zh-CN")
    }
}

func runTranscribe(wavPath: String, localeHint: String?) {
    guard FileManager.default.fileExists(atPath: wavPath) else {
        emitJson(["ok": false, "code": "file-not-found", "error": "音频文件不存在：\(wavPath)"])
        exit(1)
    }
    guard ensureSpeechAccess() else {
        emitJson(["ok": false, "code": "speech-denied", "error": "macOS 语音识别权限未授予，请在系统设置 → 隐私与安全性 → 语音识别 中允许访问，或在插件设置中切换云端 Whisper / SenseVoice。"])
        exit(2)
    }

    let locale = resolveLocale(localeHint)
    guard let recognizer = SFSpeechRecognizer(locale: locale), recognizer.isAvailable else {
        emitJson(["ok": false, "code": "recognizer-unavailable", "error": "macOS 语音识别服务（\(locale.identifier)）当前不可用。"])
        exit(3)
    }

    let req = SFSpeechURLRecognitionRequest(url: URL(fileURLWithPath: wavPath))
    req.shouldReportPartialResults = false
    if recognizer.supportsOnDeviceRecognition {
        req.requiresOnDeviceRecognition = true
    }

    let sem = DispatchSemaphore(value: 0)
    var bestText = ""
    var errorMsg: String?

    recognizer.recognitionTask(with: req) { result, error in
        if let res = result {
            bestText = res.bestTranscription.formattedString
            if res.isFinal {
                sem.signal()
            }
        } else if let err = error {
            errorMsg = err.localizedDescription
            sem.signal()
        }
    }

    let waitResult = sem.wait(timeout: .now() + 45)
    if waitResult == .timedOut {
        emitJson(["ok": false, "code": "timeout", "error": "macOS 语音识别超时。"])
        exit(4)
    }
    if let err = errorMsg, bestText.isEmpty {
        emitJson(["ok": false, "code": "recognition-failed", "error": err])
        exit(5)
    }

    emitJson([
        "ok": true,
        "text": bestText.trimmingCharacters(in: .whitespacesAndNewlines),
        "locale": locale.identifier,
        "onDevice": req.requiresOnDeviceRecognition
    ])
}

let args = CommandLine.arguments
let mode = args.count > 1 ? args[1].lowercased() : "status"
switch mode {
case "status":
    runStatus()
case "record":
    guard args.count > 2 else {
        emitJson(["type": "error", "error": "用法：dougong-voice-helper record <out.wav>"])
        exit(1)
    }
    runRecord(outPath: args[2])
case "transcribe":
    guard args.count > 2 else {
        emitJson(["ok": false, "error": "用法：dougong-voice-helper transcribe <in.wav> [locale]"])
        exit(1)
    }
    let hint = args.count > 3 ? args[3] : nil
    runTranscribe(wavPath: args[2], localeHint: hint)
default:
    emitJson(["ok": false, "error": "未知子命令：\(mode)"])
    exit(1)
}
