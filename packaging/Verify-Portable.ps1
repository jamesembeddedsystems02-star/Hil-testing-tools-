# Validate the exact bytes of the archive, then run its extracted self-contained application.
$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path 'Global-Scalar-HIL-Testing-Setup-win-x64.zip').Path
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$declared = (Get-Content 'Global-Scalar-HIL-Testing-Setup-win-x64.sha256' -Raw).Trim()
if ($declared -cne "$sha  Global-Scalar-HIL-Testing-Setup-win-x64.zip") { throw 'ZIP checksum mismatch' }

$root = Join-Path $env:RUNNER_TEMP ("HIL portable check " + [guid]::NewGuid())
$extracted = Join-Path $root 'Extracted package'
$evidence = Join-Path $root 'Evidence folder'
$null = New-Item -ItemType Directory -Path $evidence -Force
try {
    Expand-Archive -LiteralPath $zip -DestinationPath $extracted
    function Get-Manifest($directory) {
        $directory = (Resolve-Path $directory).Path
        @(Get-ChildItem -LiteralPath $directory -File -Recurse -Force | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($directory, $_.FullName)
            "$relative $((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)"
        } | Sort-Object)
    }
    $expected = Get-Manifest 'portable'
    $actual = Get-Manifest $extracted
    if (($expected.Count -eq 0) -or (Compare-Object $expected $actual -CaseSensitive)) { throw 'Archive differs from staged package' }
    $exe = Join-Path $extracted 'Hil.Desktop.exe'
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $root 'Native extract'
    # Empty runner-local working directory, not source or executable directory.
    $process = Start-Process -FilePath $exe -ArgumentList ('--portable-startup-check "' + $evidence + '"') -WorkingDirectory $evidence -PassThru
    try {
        if (!$process.WaitForExit(90000)) { throw 'Extracted app exceeded 90-second deadline' }
        $report = Join-Path $evidence 'startup-evidence.json'
        if (!(Test-Path -LiteralPath $report)) { throw "No deployment evidence; exit $($process.ExitCode)" }
        $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        Get-Content -LiteralPath $report | Write-Host
        if ($process.ExitCode -ne 0 -or $result.verdict -cne 'PASS' -or
            $result.executable -ine $exe -or $result.checks.Count -ne 16 -or
            !(Test-Path -LiteralPath (Join-Path $evidence 'Learner exercise.gshil'))) { throw 'Extracted executable check failed or evidence incomplete' }
        [ordered]@{
            commit = $env:GITHUB_SHA
            archiveSha256 = $sha
            verifiedFiles = $actual.Count
            processExitCode = $process.ExitCode
            startup = $result
        } | ConvertTo-Json -Depth 6 | Set-Content 'portable-startup-evidence.json' -Encoding utf8
        Write-Host "PORTABLE-STARTUP PASS: $($actual.Count) archive files verified; extracted executable exited 0."
    }
    finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
