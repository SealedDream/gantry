# Fixture for suite-status-test.ps1 / run-suites.ps1 (V13-TEST-DRIVER): five checks pass, then the suite crashes the way
# test-connect-as did (an exception the suite does not catch) and still prints its summary from finally.
param([string]$OutDir = '')
$results = [System.Collections.Generic.List[string]]::new()
try {
    1..5 | ForEach-Object { $results.Add("PASS check $_") }
    throw [System.InvalidOperationException]::new('ElementNotAvailableException (simulated): element is not available')
    $results.Add('PASS check 6')
}
finally {
    $results | ForEach-Object { $_ }
    $pass = @($results | Where-Object { $_ -like 'PASS *' }).Count
    $fail = @($results | Where-Object { $_ -like 'FAIL *' }).Count
    "TOTAL $pass passed, $fail failed"
}
