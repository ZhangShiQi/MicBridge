import SwiftUI
import AVFoundation
import Network

// A tap supplies noninterleaved Float32 samples. Preserve fractional position across
// tap boundaries when a device chooses a rate other than the requested 48 kHz.
final class PCMEncoder {
    private var previous: Float?
    private var position = 0.0
    func encode(_ buffer: AVAudioPCMBuffer) -> Data {
        guard let channels = buffer.floatChannelData else { return Data() }
        let step = buffer.format.sampleRate / 48000
        var pcm = [Int16]()
        pcm.reserveCapacity(Int(Double(buffer.frameLength) / step) + 2)
        for i in 0..<Int(buffer.frameLength) {
            let sample = channels[0][i]
            if let last = previous {
                while position < 1 {
                    let value = last + Float(position) * (sample - last)
                    pcm.append(Int16(clamping: Int((max(-1, min(1, value)) * 32767).rounded())).littleEndian)
                    position += step
                }
                position -= 1
            }
            previous = sample
        }
        return pcm.withUnsafeBytes { Data($0) }
    }
}

// All socket state belongs to the serial queue. At most four audio blocks are in flight.
final class WiFiSender {
    let queue = DispatchQueue(label: "MicBridge.WiFi")
    let slots = DispatchSemaphore(value: 4)
    let host: NWEndpoint.Host
    let report: (String) -> Void
    let onConnected: () -> Void
    private var connection: NWConnection?
    private var running = true
    private var ready = false

    init(host: String, onConnected: @escaping () -> Void, report: @escaping (String) -> Void) {
        self.host = NWEndpoint.Host(host)
        self.onConnected = onConnected
        self.report = report
    }
    func start() { queue.async { self.connect() } }
    private func connect() {
        guard running else { return }
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let parameters = NWParameters(tls: nil, tcp: tcp)
        parameters.requiredInterfaceType = .wifi
        let c = NWConnection(host: host, port: 48620, using: parameters)
        connection = c
        c.stateUpdateHandler = { [weak self, weak c] state in
            guard let self = self, let c = c, self.connection === c else { return }
            switch state {
            case .ready:
                c.send(content: Data("MBR1".utf8), completion: .contentProcessed { [weak self, weak c] error in
                    guard let self = self, let c = c, self.connection === c else { return }
                    if error != nil { self.retry(c); return }
                    self.ready = true
                    self.onConnected()
                    self.report("正在传音 · 可锁屏")
                })
            case .failed, .waiting: self.retry(c)
            default: break
            }
        }
        c.start(queue: queue)
    }
    private func retry(_ c: NWConnection) {
        guard running, connection === c else { return }
        connection = nil
        ready = false
        c.cancel()
        report("等待电脑 · 正在重连")
        queue.asyncAfter(deadline: .now()+2) { self.connect() }
    }
    func submit(_ data: Data) {
        guard !data.isEmpty, slots.wait(timeout: .now()) == .success else { return }
        queue.async {
            guard self.ready, let c = self.connection else { self.slots.signal(); return }
            c.send(content: data, completion: .contentProcessed { error in
                self.slots.signal()
                if error != nil { self.retry(c) }
            })
        }
    }
    func stop() {
        queue.async {
            self.running = false
            self.ready = false
            self.connection?.cancel()
            self.connection = nil
        }
    }
}

final class Microphone: ObservableObject {
    @Published var active = false
    @Published var status = "准备就绪"
    private var engine: AVAudioEngine?
    private var sender: WiFiSender?
    private var sessionID = UUID()
    private var interruption: NSObjectProtocol?

    init() {
        interruption = NotificationCenter.default.addObserver(forName: AVAudioSession.interruptionNotification, object: nil, queue: .main) { [weak self] event in
            guard let type = event.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt,
                  type == AVAudioSession.InterruptionType.began.rawValue else { return }
            self?.stop("录音被系统中断，请回到 App 重新开始")
        }
    }
    deinit { if let interruption = interruption { NotificationCenter.default.removeObserver(interruption) } }
    func start(_ host: String, onConnected: @escaping () -> Void) {
        guard !active else { return }
        guard IPv4Address(host) != nil else { status = "请输入 Windows 显示的局域网 IPv4 地址"; return }
        active = true
        let token = UUID()
        sessionID = token
        status = "请求麦克风权限"
        AVAudioSession.sharedInstance().requestRecordPermission { granted in
            DispatchQueue.main.async {
                guard self.sessionID == token else { return }
                guard granted else { self.stop("请在设置中允许麦克风访问"); return }
                do {
                    let session = AVAudioSession.sharedInstance()
                    try session.setCategory(.record, mode: .measurement)
                    try session.setPreferredSampleRate(48000)
                    try session.setActive(true)
                    let engine = AVAudioEngine()
                    self.engine = engine
                    let node = engine.inputNode
                    let format = node.outputFormat(forBus: 0)
                    guard format.sampleRate > 0, format.channelCount > 0, format.commonFormat == .pcmFormatFloat32, !format.isInterleaved else {
                        self.stop("当前麦克风格式不可用"); return
                    }
                    let sender = WiFiSender(host: host, onConnected: {
                        DispatchQueue.main.async {
                            if self.sessionID == token { onConnected() }
                        }
                    }) { text in
                        DispatchQueue.main.async { if self.sessionID == token { self.status = text } }
                    }
                    self.sender = sender
                    let encoder = PCMEncoder()
                    node.installTap(onBus: 0, bufferSize: 960, format: format) { buffer, _ in
                        sender.submit(encoder.encode(buffer))
                    }
                    engine.prepare()
                    try engine.start()
                    self.status = "正在连接电脑"
                    sender.start()
                } catch { self.stop(error.localizedDescription) }
            }
        }
    }
    func stop(_ message: String = "已停止") {
        sessionID = UUID()
        if let engine = engine {
            engine.stop()
            if sender != nil { engine.inputNode.removeTap(onBus: 0) }
        }
        engine = nil
        sender?.stop()
        sender = nil
        try? AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation)
        active = false
        status = message
    }
}

@main struct MicBridgePhoneApp: App {
    @StateObject private var mic = Microphone()
    @AppStorage("receiverIPv4") private var lastAddress = ""
    @AppStorage("receiverIPv4History") private var storedHistory = ""
    @State private var address = UserDefaults.standard.string(forKey: "receiverIPv4") ?? ""
    @FocusState private var editingAddress: Bool

    private var recentAddresses: [String] {
        storedHistory.split(separator: ",").map { String($0) }
    }

    private func startTransmission() {
        let host = address.trimmingCharacters(in: .whitespacesAndNewlines)
        editingAddress = false
        mic.start(host) {
            let ordered = [host] + recentAddresses.filter { $0 != host }
            storedHistory = ordered.prefix(10).joined(separator: ",")
            lastAddress = host
        }
    }
    var body: some Scene {
        WindowGroup {
            NavigationView {
                Form {
                    Section("Windows 接收端") {
                        HStack {
                            TextField("电脑的局域网 IPv4", text: $address)
                                .keyboardType(.numbersAndPunctuation).autocorrectionDisabled()
                                .focused($editingAddress)
                            if !recentAddresses.isEmpty {
                                Menu {
                                    ForEach(recentAddresses, id: \.self) { host in
                                        Button(host) {
                                            address = host
                                            editingAddress = false
                                        }
                                    }
                                } label: {
                                    Image(systemName: "chevron.down")
                                        .frame(width: 44, height: 44)
                                }
                                .accessibilityLabel("选择连接成功过的电脑")
                            }
                        }
                        .disabled(mic.active)
                    }
                    Section {
                        Label(mic.status, systemImage: mic.active ? "mic.fill" : "mic")
                        Button(mic.active ? "停止传音" : "开始传音") {
                            if mic.active { mic.stop() } else { startTransmission() }
                        }
                    } footer: {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("在电脑上选择 iPhone · Wi-Fi 直连，然后点开始处理。")
                            let info = Bundle.main.infoDictionary
                            let version = info?["CFBundleShortVersionString"] as? String ?? "?"
                            let build = info?["CFBundleVersion"] as? String ?? "?"
                            Text("MicBridge \(version) (\(build))")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                    }
                }.navigationTitle("MicBridge")
            }.navigationViewStyle(.stack)
        }
    }
}
