using Bastion.Shell;

// Unit tests for ModalChain (V13-B1). One PASS or FAIL line per test; exit code = failures.
var failures = 0;
void Test(string name, Action body)
{
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
void True(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }

Test("no dialog closed yet: a new dialog plays its entrance", () => True(!ModalChain.Follows(0, 5000), "closedAt 0"));
Test("host-key prompt 60 ms after the connect sheet closed: continues it", () => True(ModalChain.Follows(10_000, 10_060), "60 ms"));
Test("at the window's edge: still one", () => True(ModalChain.Follows(10_000, 10_000 + ModalChain.WindowMs), "edge"));
Test("a dialog opened a second later: new, plays its entrance", () => True(!ModalChain.Follows(10_000, 11_000), "1 s"));
Test("clock before the close (never expected): not a chain", () => True(!ModalChain.Follows(10_000, 9_000), "backwards"));
return failures;
