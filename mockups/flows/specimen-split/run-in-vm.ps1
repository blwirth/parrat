# Runs inside the Windows VM (as SYSTEM, via utmctl exec): fetches the capture bundle from the Mac,
# then runs Capture.exe in the logged-in user's desktop session, where the screen can be read.
param([string]$Url, [string]$RunId)
$root = 'C:\parrat-flow'
$status = 'C:\Windows\Temp\parrat-flow-status.txt'
Remove-Item $status -ErrorAction SilentlyContinue
try {
    # A capture left over from a failed run holds the folder open.
    Get-Process Capture -ErrorAction SilentlyContinue | Stop-Process -Force
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $root | Out-Null
    & curl.exe -s -f -o "$root\bundle.zip" $Url
    if ($LASTEXITCODE -ne 0) { throw "download failed ($LASTEXITCODE)" }
    & tar.exe -xf "$root\bundle.zip" -C $root
    Remove-Item "$root\bundle.zip"

    $user = (Get-CimInstance Win32_ComputerSystem).UserName
    if (-not $user) { throw 'no user is logged in to the desktop' }
    $run = "`"$root\win-x64\Capture.exe`" `"$root\samples`" `"$root\shots`""
    & schtasks.exe /create /tn ParratFlowCapture /tr $run /sc once /st 23:59 /ru $user /it /f | Out-Null
    & schtasks.exe /run /tn ParratFlowCapture | Out-Null

    $deadline = (Get-Date).AddSeconds(150)
    while (-not (Test-Path "$root\shots\finished.txt") -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    & schtasks.exe /delete /tn ParratFlowCapture /f | Out-Null

    $names = (Get-ChildItem "$root\shots" -Filter *.png -ErrorAction SilentlyContinue | ForEach-Object Name) -join ','
    $log = Get-Content "$root\shots\capture.log" -Raw -ErrorAction SilentlyContinue
    [IO.File]::WriteAllText($status, "run=$RunId`nshots=$names`n$log")
} catch {
    [IO.File]::WriteAllText($status, "run=$RunId`nERROR: $_")
}
