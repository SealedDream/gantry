using Bastion.Shell;

// Unit tests for SearchQuery (WIN-SPEED-CTRLF). One PASS or FAIL line per test; exit code = failures.
var failures = 0;
void Test(string name, Func<bool> body)
{
    bool ok;
    try { ok = body(); } catch (Exception) { ok = false; }
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
    if (!ok) failures++;
}

Test("normalize trims", () => SearchQuery.Normalize("  web 01 ") == "web 01");
Test("normalize: null is empty", () => SearchQuery.Normalize(null) == "");
Test("a typed key needs a pass", () => SearchQuery.NeedsPass("w", ""));
Test("a deleted key needs a pass", () => SearchQuery.NeedsPass("we", "web"));
Test("Esc already applied the empty query: no second pass", () => !SearchQuery.NeedsPass("", ""));
Test("a trailing blank shows the same rows: no pass", () => !SearchQuery.NeedsPass("web ", "web"));
Test("case counts as a change (the filter is the judge)", () => SearchQuery.NeedsPass("Web", "web"));
Test("clearing a shown query needs a pass", () => SearchQuery.NeedsPass("", "web"));

return failures;
