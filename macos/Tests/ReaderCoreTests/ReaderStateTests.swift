import Foundation
import CoreGraphics
import ReaderCore

final class ReaderStateTests {
    let region = ReadingRegion(rect: CGRect(x: -200, y: 100, width: 400, height: 100), layout: "test")

    func testLateResultsAndManualHistoryIsolation() {
        var state = ReaderState()
        let initial = state.beginManual()
        state.didStartManual("完整手动全文")
        let auto = state.startAuto(region)
        expectFalse(state.accepts(initial))
        expectTrue(state.accepts(auto))
        state.pauseAuto()
        expectFalse(state.accepts(auto))
        expectEqual(state.replayText, "完整手动全文")
        expectNotNil(state.resumeAuto())
        state.stop()
        expectEqual(state.autoRegion, region)
        expectEqual(state.replayText, "完整手动全文")
    }

    func testRegionAndInterludes() {
        var s = ReaderState(); s.setAutoRegion(region)
        expectEqual(s.automatic, .stopped)
        expectEqual(s.autoRegion, region)
        let token = s.startAuto(region); _ = s.invalidate(); s.beginInterlude()
        expectFalse(s.accepts(token)); expectEqual(s.interludeReturnsToRunning, true)
        s.beginInterlude(); s.finishInterlude(); expectEqual(s.automatic, .running)
        s.pauseAuto(); s.beginInterlude(); s.finishInterlude(); expectEqual(s.automatic, .paused)
        for cancel in 0..<4 {
            _ = s.startAuto(region); s.beginInterlude()
            switch cancel {
            case 0: s.pauseAuto()
            case 1: s.stop()
            case 2: s.setLocked(true); s.setLocked(false)
            default: _ = s.beginManual()
            }
            s.finishInterlude(); expectTrue(s.automatic != .running); expectEqual(s.autoRegion, region)
        }
        expectNil(ReaderState().autoRegion)
    }

    func testRepeatedReselectionPreservesOriginalState() {
        var state = ReaderState()
        _ = state.startAuto(region)
        state.beginAutoSelection()
        state.beginAutoSelection()
        state.cancelAutoSelection()
        expectEqual(state.automatic, .running)
        expectEqual(state.autoRegion, region)
        state.pauseAuto()
        state.beginAutoSelection()
        state.cancelAutoSelection()
        expectEqual(state.automatic, .paused)
    }

    func testLockCannotRestartAfterCancelOrUnlock() {
        var state = ReaderState()
        _ = state.startAuto(region)
        state.beginAutoSelection()
        state.setLocked(true)
        state.cancelAutoSelection()
        expectNil(state.resumeAuto())
        state.setLocked(false)
        expectEqual(state.automatic, .paused)
        expectNotNil(state.resumeAuto())
    }

    func testPauseWithoutAutoDoesNotStartIt() {
        var state = ReaderState()
        state.pauseAuto()
        expectEqual(state.automatic, .stopped)
        expectNil(state.resumeAuto())
    }

    func testExplicitPauseDuringReselectionSurvivesCancel() {
        var state = ReaderState()
        _ = state.startAuto(region)
        state.beginAutoSelection()
        state.pauseAuto()
        state.cancelAutoSelection()
        expectEqual(state.automatic, .paused)
    }
}
