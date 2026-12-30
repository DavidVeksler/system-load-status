import Foundation

@main
enum CheckoutSmoke {
    static func main() {
        let root = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
        guard let rows = Developer.checkouts(root: root) else {
            preconditionFailure("Checkout scan failed")
        }

        let linked = rows.filter { !$0.primary }
        precondition(rows.filter(\.primary).map(\.displayName) == ["Example"],
                     "A symlink alias must not duplicate the primary checkout")
        precondition(rows.first(where: \.primary)?.lastCommit == Date(timeIntervalSince1970: 1704067200))
        precondition(linked.allSatisfy { $0.lastCommit == nil })
        precondition(linked.count == 4 && Set(linked.map(\.displayName)).count == 4,
                     "Same-named worktrees must have distinct labels")
        precondition(linked.contains { $0.location == "alpha/group/Example" && $0.finderURL != nil })
        precondition(linked.contains { $0.location == "bravo/group/Example" && $0.status == "1 changed" })
        precondition(linked.contains { $0.location == "charlie/Example" &&
            $0.status == "Missing · Locked" && $0.finderURL == nil })
        precondition(linked.contains { $0.location == "delta/Example" &&
            $0.status == "Prunable" && $0.finderURL == nil })
    }
}
