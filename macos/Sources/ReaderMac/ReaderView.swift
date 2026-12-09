import SwiftUI
import AVFoundation
import ReaderCore

enum ReaderPanelSize {
    static let initial = CGSize(width: 620, height: 654)
    static let minimum = CGSize(width: 580, height: 604)
}

struct ReaderView: View {
    @ObservedObject var model: ReaderController
    private let voices = SpeechService.voices
    private let accent = Color(red: 201/255, green: 185/255, blue: 248/255)
    private let surface = Color(red: 36/255, green: 36/255, blue: 44/255)
    private let canvas = Color(red: 24/255, green: 24/255, blue: 30/255)

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 9) {
                Image(systemName: "waveform").foregroundStyle(accent).font(.title).accessibilityHidden(true)
                Text("VoiceOver++").font(.system(size: 25, weight: .bold))
                Spacer()
                Button("按键帮助") { Task { await model.openShortcutHelp() } }
            }.padding(.bottom, 2)
            group("语音设置") {
                HStack(spacing: 16) {
                    voicePicker("中文声音", selection: $model.settings.chineseVoice, prefix: "zh")
                    slider("中文语速", value: $model.settings.speechRate, range: 0.1...1)
                }
                HStack(spacing: 16) {
                    voicePicker("英文声音", selection: $model.settings.englishVoice, prefix: "en")
                    slider("英文语速", value: $model.settings.englishRate, range: 0.1...1)
                }
                HStack(spacing: 16) {
                    Toggle("中英自动切换", isOn: $model.settings.autoEnglish).frame(maxWidth: .infinity, alignment: .leading)
                    slider("音量", value: $model.settings.volume, range: 0...1, percentage: true)
                }
            }
            group("识别与复制") {
                HStack(spacing: 16) {
                    settingsRow("识别引擎") {
                        Picker("识别引擎", selection: $model.settings.engine) {
                            ForEach(OcrEngine.allCases, id: \.self) { Text($0.title).tag($0) }
                        }.labelsHidden()
                    }
                    settingsRow("复制组合") {
                        Picker("复制组合", selection: $model.settings.copyShortcut) {
                            ForEach(CopyShortcut.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                        }.labelsHidden()
                    }
                }
                if !model.offlineAvailable { Text("此版本未携带离线模型").font(.caption).foregroundStyle(.secondary) }
            }
            HStack {
                Text("朗读内容").font(.headline)
                Spacer()
                if model.progress.total > 0 {
                    Text("第 \(model.progress.current) / \(model.progress.total) 段").monospacedDigit()
                } else if model.state.automatic != .stopped {
                    if model.state.interludeReturnsToRunning != nil { Text("临时插读") }
                    else if model.state.automatic == .paused { Text("字幕已挂起") }
                    else { Text(model.state.subtitleSpeechPaused ? "字幕语音已暂停" : "自动字幕") }
                }
            }
            Text(model.status).font(.callout).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true).accessibilityLabel("状态，" + model.status)
            ProgressView(value: Double(model.progress.finished), total: Double(max(1, model.progress.total)))
                .progressViewStyle(.linear).tint(accent).accessibilityLabel("朗读进度")
            ScrollView {
                Text(verbatim: model.text).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading)
            }.accessibilityLabel("只读朗读预览").padding(10).frame(minHeight: 42, maxHeight: .infinity)
                .background(surface, in: RoundedRectangle(cornerRadius: 8))
            HStack {
                Label("CapsLock 快捷键", systemImage: "keyboard").font(.headline)
                Spacer()
                Text(model.shortcutStatus.title).foregroundStyle(model.shortcutStatus == .enabled ? Color.green : Color.red)
            }.accessibilityElement(children: .combine)
            HStack(spacing: 12) {
                ForEach(PrivacyPermission.allCases, id: \.self) { item in
                    if item != .accessibility { Divider().frame(height: 26) }
                    permission(item)
                }
            }.padding(10).background(surface, in: RoundedRectangle(cornerRadius: 8))
            HStack {
                Button("测试声音") { model.testVoice() }
                Spacer()
                Button("保存设置") { model.saveSettings() }.buttonStyle(.borderedProminent).tint(accent)
                Button("退出") { NSApp.terminate(nil) }
            }
        }
        .padding(18).frame(minWidth: ReaderPanelSize.minimum.width, minHeight: ReaderPanelSize.minimum.height)
        .background(canvas).preferredColorScheme(.dark)
    }

    private func group<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(.headline)
            VStack(alignment: .leading, spacing: 7) { content() }
                .padding(.horizontal, 12).padding(.vertical, 9)
                .background(surface, in: RoundedRectangle(cornerRadius: 8))
        }
    }
    private func settingsRow<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        HStack(spacing: 8) {
            Text(title).frame(width: 56, alignment: .leading).accessibilityHidden(true)
            content().frame(maxWidth: .infinity, alignment: .leading)
        }
    }
    private func voicePicker(_ title: String, selection: Binding<String>, prefix: String) -> some View {
        settingsRow(title) {
            Picker(title, selection: selection) {
                Text("系统默认").tag("")
                if !selection.wrappedValue.isEmpty && !voices.contains(where: { $0.identifier == selection.wrappedValue }) {
                    Text("原声音不可用").tag(selection.wrappedValue)
                }
                ForEach(voices.filter { $0.language.hasPrefix(prefix) }, id: \.identifier) { voice in
                    Text("\(voice.name) · \(voice.language)").tag(voice.identifier)
                }
            }.labelsHidden()
        }
    }
    private func slider(_ title: String, value: Binding<Float>, range: ClosedRange<Float>, percentage: Bool = false) -> some View {
        settingsRow(title) {
            HStack(spacing: 8) {
                Slider(value: Binding(get: { value.wrappedValue }, set: { value.wrappedValue = ($0 * 100).rounded() / 100 }), in: range)
                    .tint(accent).accessibilityLabel(title)
                Text(percentage ? "\(Int((value.wrappedValue * 100).rounded()))%" : String(format: "%.2f", value.wrappedValue))
                    .font(.caption.monospacedDigit()).foregroundStyle(.secondary).frame(width: 36, alignment: .trailing)
            }
        }
    }
    private func permission(_ item: PrivacyPermission) -> some View {
        let granted = model.grantedPermissions.contains(item)
        let state = granted ? "已授权" : "未授权"
        return HStack(spacing: 5) {
            VStack(alignment: .leading, spacing: 2) {
                Text(item.title).font(.callout.weight(.medium))
                Text(state).font(.caption).foregroundStyle(granted ? Color.green : Color.secondary)
            }.accessibilityElement(children: .ignore).accessibilityLabel("\(item.title)：\(state)")
            Spacer(minLength: 2)
            if model.offersPermissionSettings(item) {
                Button("打开设置") { model.openPermissionSettings(item) }
                    .accessibilityLabel("打开\(item.title)设置")
                    .help("在系统设置中打开“\(item.title)”权限页面")
            } else {
                let requesting = model.requestingPermission == item
                Button(requesting ? "申请中…" : "申请权限") { Task { await model.requestPermission(item) } }
                    .disabled(model.requestingPermission != nil)
                    .accessibilityLabel(requesting ? "正在申请\(item.title)权限" : "申请\(item.title)权限")
                    .help("由 macOS 请求“\(item.title)”权限")
            }
        }.controlSize(.small).frame(maxWidth: .infinity, alignment: .leading)
    }
}
