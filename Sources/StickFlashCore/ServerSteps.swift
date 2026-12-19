import Foundation

/// Splits a stick's README into its numbered steps and the notes after them, so the app can lay them out.
public enum ServerSteps {
    public static func parse(_ text: String) -> (steps: [String], notes: [String]) {
        var steps: [String] = [], notes: [String] = [], ended = false
        for line in text.components(separatedBy: .newlines) {
            let t = line.trimmingCharacters(in: .whitespaces)
            if t.isEmpty { ended = !steps.isEmpty; continue }
            if !ended, let dot = t.firstIndex(of: "."), Int(t[..<dot]) != nil {
                steps.append(t[t.index(after: dot)...].trimmingCharacters(in: .whitespaces))
            } else if ended {
                notes.append(t)
            } else if !steps.isEmpty {
                steps[steps.count - 1] += " " + t
            }
        }
        return (steps, notes)
    }
}
