import Foundation
// U107: Telnet reads as allowed when the setting is on and no policy forbids it. Run by telnet-policy-test.sh.
var failures = 0
func check(_ ok: Bool, _ what: String) { print("\(ok ? "PASS" : "FAIL") \(what)"); if !ok { failures += 1 } }

check(TelnetPolicyRule.allowed(lock: nil, value: "true"), "allow-telnet true, no policy: allowed")
check(!TelnetPolicyRule.allowed(lock: nil, value: "false"), "allow-telnet false: off")
check(!TelnetPolicyRule.allowed(lock: nil, value: ""), "allow-telnet unset: off")
check(!TelnetPolicyRule.allowed(lock: nil, value: nil), "no settings model: off")
check(!TelnetPolicyRule.allowed(lock: "Managed by IT", value: "true"), "managed policy forbids: off even when on")
exit(failures == 0 ? 0 : 1)
