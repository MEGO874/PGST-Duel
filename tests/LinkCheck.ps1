$ErrorActionPreference='Stop'
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    foreach($test in 'test-native.py','test-link.py','test-mock.py'){
        python -I -B "tests/$test"
        if($LASTEXITCODE){throw "Failed $test"}
    }
} finally {Pop-Location}
