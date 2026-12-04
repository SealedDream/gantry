# Fixture for suite-status-test.ps1 / run-suites.ps1 (V13-TEST-DRIVER): runs to its end, every check passes.
param([string]$OutDir = '')
$results = [System.Collections.Generic.List[string]]::new()
try { 1..3 | ForEach-Object { $results.Add("PASS check $_") } }
finally {
    $results | ForEach-Object { $_ }
    "TOTAL $(@($results | Where-Object { $_ -like 'PASS *' }).Count) passed, 0 failed"
}
