$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $out='windows/bin/Release'
    $exe=Get-Item "$out/MicBridge.exe"
    $version=$exe.VersionInfo.FileVersion -replace '\.0$',''
    $process=Start-Process $exe.FullName -ArgumentList '--check' -PassThru -Wait -WindowStyle Hidden
    if($process.ExitCode -ne 0){throw "Audio self-test failed: $($process.ExitCode)"}
    if((Get-FileHash "$out/vendor/VBCABLE.zip").Hash -ne 'BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90'){throw 'Unexpected VB-CABLE package'}
    New-Item -ItemType Directory -Path dist -Force | Out-Null
    Compress-Archive -LiteralPath $exe.FullName,"$out/vendor",'README.md' -DestinationPath "dist/MicBridge-$version-Windows.zip" -Force
} finally {Pop-Location}
