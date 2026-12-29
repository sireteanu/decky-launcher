# Runs an old launcher against a local update server and checks what it does, on real Windows.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$work = Join-Path $env:RUNNER_TEMP 'selfupdate'
$web = "$work\web"; $app = "$work\app"
New-Item -ItemType Directory -Force $web, $app, "$work\src" | Out-Null
$new = [version](Get-Item "$root\DeckyLauncher.exe").VersionInfo.FileVersion
$tag = 'v' + $new.ToString(3)

# The same program, built as version 0.1.0 and pointed at the local server.
Copy-Item "$root\src\*" "$work\src"
(Get-Content "$work\src\Program.cs" -Raw) -replace 'Version\("[\d.]+"\)\]', 'Version("0.1.0.0")]' | Set-Content "$work\src\Program.cs"
& $csc /nologo /define:TEST /target:winexe "/out:$work\old.exe" "/resource:$root\src\app.ico,app.ico" "/resource:$root\src\tray-green.ico,tray-green.ico" "/resource:$root\src\tray-amber.ico,tray-amber.ico" "/resource:$root\src\tray-red.ico,tray-red.ico" "/win32manifest:$root\src\app.manifest" /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "$work\src\*.cs"
if ($LASTEXITCODE) { throw 'old build failed' }
New-Item -ItemType Directory -Force "$work\bad" | Out-Null
Set-Content "$work\bad\bad.cs" "[assembly: System.Reflection.AssemblyVersion(`"$new`")] class P { static int Main() { return 3; } }"
& $csc /nologo /target:winexe "/out:$work\bad\DeckyLauncher.exe" "$work\bad\bad.cs"
if ($LASTEXITCODE) { throw 'bad build failed' }

$server = Start-Process python -ArgumentList '-m', 'http.server', '8123', '--bind', '127.0.0.1', '--directory', $web -PassThru -WindowStyle Hidden
$env:DL_TEST_URL = 'http://127.0.0.1:8123/'
function Offer($exe) {
    Copy-Item $exe "$web\DeckyLauncher.exe" -Force
    $hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
    $asset = @{ name = 'DeckyLauncher.exe'; size = (Get-Item $exe).Length; digest = "sha256:$hash"; browser_download_url = 'http://127.0.0.1:8123/DeckyLauncher.exe' }
    ConvertTo-Json -Depth 5 -InputObject @(@{ tag_name = $tag; draft = $false; prerelease = $false; assets = @($asset) }) | Set-Content "$web\index.html"
}
function Until($what, $seconds, $test) {
    for ($i = 0; $i -lt $seconds * 2; $i++) { if (& $test) { "ok    $what"; return }; Start-Sleep -Milliseconds 500 }
    throw "FAIL  $what"
}
$exe = "$app\DeckyLauncher.exe"
$log = "$env:LOCALAPPDATA\DeckyLauncher\launcher.log"
function Running { @(Get-Process DeckyLauncher -ErrorAction SilentlyContinue) }
try {
    Start-Sleep 2
    Offer "$work\bad\DeckyLauncher.exe"
    Copy-Item "$work\old.exe" $exe
    $old = Start-Process $exe -ArgumentList '--tray' -PassThru
    Until 'a new version that will not start is undone' 60 { (Test-Path $log) -and (Select-String -Path $log -Pattern "didn't start" -Quiet) }
    Until 'the old version is back in place' 10 { (Test-Path $exe) -and (Get-Item $exe).VersionInfo.FileVersion -eq '0.1.0.0' }
    if ($old.HasExited) { throw 'FAIL  the old version stopped running' }
    'ok    the old version kept running'
    Stop-Process $old -Force; Start-Sleep 1

    Offer "$root\DeckyLauncher.exe"
    $old = Start-Process $exe -PassThru
    Until "updates itself to $tag" 60 { (Test-Path $exe) -and (Get-Item $exe).VersionInfo.FileVersion -eq "$new" }
    Until 'the old version closes and one copy runs' 40 { $old.HasExited -and (Running).Count -eq 1 }
    Until 'the leftover file is removed' 20 { -not (Test-Path "$exe.old") }
    Start-Sleep 6
    if ((Running).Count -ne 1) { throw 'FAIL  the new version did not keep running' }
    'ok    the new version keeps running'
    if ((Running)[0].MainWindowTitle -ne 'Decky Launcher') { throw "FAIL  the window did not come back" }
    'ok    its window is open'
    if (Select-String -Path $log -Pattern 'Icon:' -Quiet) { throw 'FAIL  an icon did not load' }
    'ok    all icons load'
}
finally {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    try { [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size); $bmp.Save("$root\screenshot.png") } catch { "No screenshot: $_" }
    if (Test-Path $log) { Copy-Item $log "$root\launcher.log"; Get-Content $log }
    Running | Stop-Process -Force
    Stop-Process $server -Force
}
