import Foundation

runTest("ReaderStateTests.testLateResultsAndManualHistoryIsolation") { ReaderStateTests().testLateResultsAndManualHistoryIsolation() }
runTest("ReaderStateTests.testRepeatedReselectionPreservesOriginalState") { ReaderStateTests().testRepeatedReselectionPreservesOriginalState() }
runTest("ReaderStateTests.testLockCannotRestartAfterCancelOrUnlock") { ReaderStateTests().testLockCannotRestartAfterCancelOrUnlock() }
runTest("ReaderStateTests.testPauseWithoutAutoDoesNotStartIt") { ReaderStateTests().testPauseWithoutAutoDoesNotStartIt() }
runTest("ReaderStateTests.testExplicitPauseDuringReselectionSurvivesCancel") { ReaderStateTests().testExplicitPauseDuringReselectionSurvivesCancel() }
runTest("SubtitleTrackerTests.testStableAndIncremental") { SubtitleTrackerTests().testStableAndIncremental() }
runTest("SubtitleTrackerTests.testReplacementAndBlank") { SubtitleTrackerTests().testReplacementAndBlank() }
runTest("SubtitleTrackerTests.testCorrectionsDoNotReplayButSensitiveChangesDo") { SubtitleTrackerTests().testCorrectionsDoNotReplayButSensitiveChangesDo() }
runTest("SubtitleTrackerTests.testLatinNumbersUnicodeAndReset") { SubtitleTrackerTests().testLatinNumbersUnicodeAndReset() }
runTest("SubtitleTrackerTests.testRejectsStaleAndInvalidSamplesWithoutMutatingEvidence") { SubtitleTrackerTests().testRejectsStaleAndInvalidSamplesWithoutMutatingEvidence() }
runTest("SubtitleTrackerTests.testCombinedEditsAndAppendedTail") { SubtitleTrackerTests().testCombinedEditsAndAppendedTail() }
runTest("SubtitleTrackerTests.testPersistentJitterUsesBoundedObservedVoting") { SubtitleTrackerTests().testPersistentJitterUsesBoundedObservedVoting() }
runTest("SubtitleTrackerTests.testPunctuationChangesDoNotReplayContent") { SubtitleTrackerTests().testPunctuationChangesDoNotReplayContent() }
runTest("SubtitleTrackerTests.testInjectedWordBoundariesRespectTokensAndNaturalEndings") { SubtitleTrackerTests().testInjectedWordBoundariesRespectTokensAndNaturalEndings() }
runTest("SubtitleTrackerTests.testSystemWordBoundaryUsesCharacterOffsets") { SubtitleTrackerTests().testSystemWordBoundaryUsesCharacterOffsets() }
runTest("InputAndSettingsTests.testPhysicalCapsAndPairedRelease") { InputAndSettingsTests().testPhysicalCapsAndPairedRelease() }
runTest("InputAndSettingsTests.testSystemShortcutsPassThrough") { InputAndSettingsTests().testSystemShortcutsPassThrough() }
runTest("InputAndSettingsTests.testCapsDoubleTapAndChordIsolation") { InputAndSettingsTests().testCapsDoubleTapAndChordIsolation() }
runTest("InputAndSettingsTests.testSettingsMigrationAndInvalidRegion") { InputAndSettingsTests().testSettingsMigrationAndInvalidRegion() }
runTest("InputAndSettingsTests.testSpeechPlanningPreservesTextAndDecimals") { InputAndSettingsTests().testSpeechPlanningPreservesTextAndDecimals() }
runTest("ReaderStateTests.testRegionAndInterludes") { ReaderStateTests().testRegionAndInterludes() }
runTest("SubtitleTrackerTests.testPrefixRetreatAndCues") { SubtitleTrackerTests().testPrefixRetreatAndCues() }
print("Assertions: \(assertionCount); failures: \(failureCount)")
exit(failureCount == 0 ? 0 : 1)
