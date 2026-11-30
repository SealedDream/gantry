/// Whether Telnet may be used (U107), kept free of the app so it has a unit test (tests/telnet-policy).
enum TelnetPolicyRule {
    /// Allowed when no managed policy forbids it and Settings → Security → Allow Telnet is on ("true").
    /// No settings model (`value` nil) reads as off.
    static func allowed(lock: String?, value: String?) -> Bool { lock == nil && value == "true" }
}
