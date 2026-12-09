import Foundation
import ReaderCore

struct SettingsStore {
    let url: URL
    init(url: URL? = nil) {
        self.url = url ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("ContinuousReader/settings.json")
    }
    func load() throws -> ReaderSettings {
        guard FileManager.default.fileExists(atPath: url.path) else { return ReaderSettings() }
        return try JSONDecoder().decode(ReaderSettings.self, from: Data(contentsOf: url))
    }
    func save(_ settings: ReaderSettings) throws {
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(settings).write(to: url, options: .atomic)
    }
}
