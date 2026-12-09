import Foundation

// 与 Windows 测试一样使用直接断言，可在没有完整 Xcode/XCTest 的 CLT 环境运行。
var assertionCount = 0
var failureCount = 0

func runTest(_ name: String, _ body: () -> Void) {
    let previous = failureCount
    body()
    print("\(previous == failureCount ? "PASS" : "FAIL") \(name)")
}

func expectTrue(_ condition: @autoclosure () -> Bool, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    assertionCount += 1
    if !condition() {
        failureCount += 1
        print("FAIL \(file):\(line) \(message)")
    }
}

func expectFalse(_ condition: @autoclosure () -> Bool, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(!condition(), message, file: file, line: line)
}

func expectEqual<T: Equatable>(_ actual: T, _ expected: T, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual == expected, "\(message) actual=\(actual) expected=\(expected)", file: file, line: line)
}

func expectNil<T>(_ actual: T?, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual == nil, message, file: file, line: line)
}

func expectNotNil<T>(_ actual: T?, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual != nil, message, file: file, line: line)
}

func expectLessThan<T: Comparable>(_ actual: T, _ expected: T, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual < expected, message, file: file, line: line)
}

func expectLessThanOrEqual<T: Comparable>(_ actual: T, _ expected: T, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual <= expected, message, file: file, line: line)
}

func expectGreaterThan<T: Comparable>(_ actual: T, _ expected: T, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual > expected, message, file: file, line: line)
}

func expectGreaterThanOrEqual<T: Comparable>(_ actual: T, _ expected: T, _ message: String = "", file: StaticString = #filePath, line: UInt = #line) {
    expectTrue(actual >= expected, message, file: file, line: line)
}
