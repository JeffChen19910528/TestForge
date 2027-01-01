<#
Installation and upgrade acceptance for Windows. Runs on a fresh VM with nothing but Windows and these files:
  powershell -ExecutionPolicy Bypass -File Acceptance.ps1 -Setup TestForge-Setup-1.1.0.exe -Zip TestForge-1.1.0-win-x64-portable.zip `
             -PreviousSetup TestForge-Setup-1.0.1.exe -Interactive -ResultFile result.json
It refuses to run where TestForge is already installed. It installs into a temporary directory and uses a temporary
data directory, and restores the user PATH.
#>
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Zip,
    [string]$PreviousSetup,
    # Also click through the wizard (needs a visible desktop session).
    [switch]$Interactive,
    [string]$ResultFile
)
$ErrorActionPreference = 'Stop'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C3B7E52-6B0E-4E9C-9C57-2E4A1F6D9B10}_is1'
if (Test-Path $uninstallKey) { throw 'TestForge is already installed for this user. Run on a clean machine or uninstall it first.' }
$Setup = (Resolve-Path $Setup).Path
$Zip = (Resolve-Path $Zip).Path
$version = (Get-Item $Setup).Name -replace '^TestForge-Setup-|\.exe$'
$work = Join-Path $env:TEMP "tf accept 驗收 $([guid]::NewGuid().ToString('N').Substring(0,6))"
$app = Join-Path $work 'installed app'
New-Item -ItemType Directory -Force $work | Out-Null
$originalPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'TestForge.lnk'
$hadDesktopLink = Test-Path $desktopLink
$env:TESTFORGE_HOME = Join-Path $work 'data'
$results = New-Object System.Collections.ArrayList
$script:auth = @{}
$port = 5733

function Test-Case([string]$Name, [scriptblock]$Body) {
    try { & $Body; [void]$results.Add([ordered]@{ name = $Name; status = 'Passed'; detail = '' }); Write-Host "PASS  $Name" }
    catch { [void]$results.Add([ordered]@{ name = $Name; status = 'Failed'; detail = "$_" }); Write-Host "FAIL  $Name`n      $_" }
}
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Invoke-Setup([string]$File, [string[]]$Extra) {
    $p = Start-Process $File -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$app`"") + $Extra) -PassThru -Wait
    Assert ($p.ExitCode -eq 0) "setup exit code $($p.ExitCode)"
}
function Uninstall {
    $entry = Get-ItemProperty $uninstallKey
    $p = Start-Process ($entry.UninstallString.Trim('"')) -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
    Assert ($p.ExitCode -eq 0) "uninstall exit code $($p.ExitCode)"
    # The uninstaller finishes from a temporary copy of itself.
    for ($i = 0; $i -lt 60 -and (Test-Path (Join-Path $app 'testforge.exe')); $i++) { Start-Sleep -Milliseconds 500 }
}
# Launches with only Windows on PATH, so nothing installed for development can be what makes it work.
function Start-Dashboard([string]$Exe) {
    $saved = $env:Path
    $env:Path = "$env:SystemRoot\System32;$env:SystemRoot"
    try { $p = Start-Process $Exe -ArgumentList 'serve', '--port', $port -PassThru -WindowStyle Hidden } finally { $env:Path = $saved }
    for ($i = 0; $i -lt 100; $i++) {
        try {
            Invoke-WebRequest "http://localhost:$port/" -UseBasicParsing | Out-Null
            # 1.1.0 and later require the API token; earlier versions have no such command.
            $script:auth = @{}
            $token = try { & $Exe token 2>$null } catch { $null }
            if ($LASTEXITCODE -eq 0 -and $token) { $script:auth = @{ Authorization = "Bearer $("$token".Trim())" } }
            return $p
        } catch { Start-Sleep -Milliseconds 200 }
    }
    Stop-Process -Id $p.Id -Force
    throw 'the dashboard did not answer'
}
function Stop-Dashboard($Process) { Stop-Process -Id $Process.Id -Force; $Process.WaitForExit(10000) | Out-Null }
function Api([string]$Method, [string]$Path, $Body) {
    $arguments = @{ Method = $Method; Uri = "http://localhost:$port/api$Path"; Headers = @{ 'X-TestForge' = '1' } + $script:auth }
    if ($Body) { $arguments.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 6)); $arguments.ContentType = 'application/json; charset=utf-8' }
    Invoke-RestMethod @arguments
}

try {
    if ($PreviousSetup) {
        $PreviousSetup = (Resolve-Path $PreviousSetup).Path
        $state = @{}
        Test-Case 'Upgrade: the previous release installs and records data' {
            Invoke-Setup $PreviousSetup @()
            Assert ((& "$app\testforge.exe" --version) -ne $version) 'previous setup already has the new version'
            $server = Start-Dashboard "$app\testforge.exe"
            try {
                $sample = Join-Path $work 'sample project'
                New-Item -ItemType Directory -Force $sample | Out-Null
                Set-Content (Join-Path $sample 'suite.testforge-api.json') -Encoding ascii -Value "{`"baseUrl`":`"http://localhost:$port`",`"tests`":[{`"name`":`"dashboard`",`"url`":`"/`",`"expect`":{`"status`":200}}]}"
                $project = Api POST '/projects' @{ path = $sample; name = 'kept project' }
                Api PUT "/projects/$($project.id)" @{ trusted = $true; settings = @{ timeoutSeconds = 123; retryCount = 1; maxParallelTargets = 1; collectCoverage = $true; disabledFrameworks = @(); categoryOrder = @(); environment = @{ KEEP = 'yes' }; qualityGate = @{ maxFailedTests = 0 } } } | Out-Null
                Api PUT '/settings' @{ maxParallelExecutions = 3; artifactRetentionDays = 45; logRetentionDays = 46; flakyWindow = 7 } | Out-Null
                Api POST '/profiles' @{ name = 'kept profile'; secrets = @{ TOKEN = 'upgrade-secret' } } | Out-Null
                $run = Api POST "/projects/$($project.id)/executions" @{ mode = 'All' }
                for ($i = 0; $i -lt 100; $i++) { $detail = Api GET "/executions/$($run.id)"; if ($detail.execution.state -notin 'Queued', 'Running') { break }; Start-Sleep -Milliseconds 200 }
                Assert ($detail.execution.passed -eq 1) "the run in the old version did not pass: $($detail.execution.state)"
                $state.project = $project.id
                $state.run = $run.id
            } finally { Stop-Dashboard $server }
        }
        Test-Case 'Upgrade: the new version installs over it while TestForge is running' {
            $server = Start-Process "$app\testforge.exe" -ArgumentList 'serve', '--port', $port -PassThru -WindowStyle Hidden
            Start-Sleep -Seconds 2
            try { Invoke-Setup $Setup @('/CLOSEAPPLICATIONS') }
            finally { if (-not $server.HasExited) { Stop-Dashboard $server } }
            Assert ((& "$app\testforge.exe" --version) -eq $version) 'the version did not change'
        }
        Test-Case 'Upgrade: history, settings, profiles and results survive the database migration' {
            $server = Start-Dashboard "$app\testforge.exe"
            try {
                $project = Api GET "/projects/$($state.project)"
                Assert ($project.name -eq 'kept project' -and $project.trusted) 'project lost'
                Assert ($project.settings.timeoutSeconds -eq 123 -and $project.settings.environment.KEEP -eq 'yes' -and $project.settings.qualityGate.maxFailedTests -eq 0) 'project settings changed'
                $settings = Api GET '/settings'
                Assert ($settings.maxParallelExecutions -eq 3 -and $settings.artifactRetentionDays -eq 45 -and $settings.flakyWindow -eq 7) 'application settings changed'
                Assert ($settings.keepLatestPerProject -ge 1) "new setting has an unusable value: $($settings.keepLatestPerProject)"
                $profiles = @((Api GET '/profiles') | Where-Object { $_.name -eq 'kept profile' })
                Assert ($profiles.Count -eq 1) "profile lost: $((Api GET '/profiles') | ConvertTo-Json -Compress)"
                $detail = Api GET "/executions/$($state.run)"
                Assert ($detail.execution.passed -eq 1 -and @($detail.items).Count -eq 1) 'old results lost'
                foreach ($format in 'html', 'json', 'xml', 'csv') { Invoke-WebRequest "http://localhost:$port/api/executions/$($state.run)/report/$format" -UseBasicParsing -Headers $script:auth | Out-Null }
                foreach ($artifact in $detail.artifacts) { Invoke-WebRequest "http://localhost:$port/api/artifacts/$($artifact.id)" -UseBasicParsing -Headers $script:auth | Out-Null }
                Api GET '/cleanup/preview' | Out-Null
                if ($script:auth.Count) { Assert ($settings.maxParallelPipelines -ge 1 -and $settings.maxParallelJobs -ge 1) 'pipeline limits are unusable after the upgrade' }
                $again = Api POST "/projects/$($state.project)/executions" @{ mode = 'Regression' }
                for ($i = 0; $i -lt 100; $i++) { $after = Api GET "/executions/$($again.id)"; if ($after.execution.state -notin 'Queued', 'Running') { break }; Start-Sleep -Milliseconds 200 }
                Assert ($after.execution.passed -eq 1 -and $after.regression.baselineId -eq $state.run) 'a new run does not compare against the old history'
            } finally { Stop-Dashboard $server }
        }
        Test-Case 'Upgrade: uninstall removes the application and keeps the data' {
            Uninstall
            Assert (-not (Test-Path "$app\testforge.exe")) 'application still present'
            Assert (Test-Path "$env:TESTFORGE_HOME\testforge.db") 'data was removed'
        }
        Remove-Item $env:TESTFORGE_HOME -Recurse -Force
    }

    Test-Case 'Silent install with default options adds no PATH entry or desktop icon' {
        Invoke-Setup $Setup @()
        Assert (Test-Path "$app\testforge.exe") 'not installed'
        Assert ([Environment]::GetEnvironmentVariable('Path', 'User') -eq $originalPath) 'PATH was changed'
        Assert ((Test-Path $desktopLink) -eq $hadDesktopLink) 'desktop icon created'
        Assert ((Get-ItemProperty $uninstallKey).DisplayVersion -eq $version) 'version is not registered'
    }
    Test-Case 'Installed application starts and serves the dashboard without development tools' {
        $server = Start-Dashboard "$app\testforge.exe"
        try {
            Assert ((Invoke-WebRequest "http://localhost:$port/" -UseBasicParsing).Content -like '*<title>TestForge</title>*') 'no dashboard'
            Assert (Test-Path "$env:TESTFORGE_HOME\testforge.db") 'no database'
            $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $port)
            Assert (-not ($listeners | Where-Object { $_.LocalAddress -notin '127.0.0.1', '::1' })) "listening beyond loopback: $($listeners.LocalAddress)"
        } finally { Stop-Dashboard $server }
    }
    Test-Case 'The API refuses a request without the token' {
        $server = Start-Dashboard "$app\testforge.exe"
        try {
            $status = try { (Invoke-WebRequest "http://localhost:$port/api/projects" -UseBasicParsing).StatusCode } catch { [int]$_.Exception.Response.StatusCode }
            Assert ($status -eq 401) "expected 401, got $status"
        } finally { Stop-Dashboard $server }
    }
    Test-Case 'Installed command line works' {
        Assert ((& "$app\testforge.exe" --version) -eq $version) 'wrong version'
        & "$app\testforge.exe" doctor | Out-Null
        Assert ($LASTEXITCODE -eq 0) "doctor exit code $LASTEXITCODE"
        & "$app\testforge.exe" project list | Out-Null
        Assert ($LASTEXITCODE -eq 0) 'project list failed'
    }
    Test-Case 'Uninstall removes files, shortcuts and registration, and keeps data' {
        Uninstall
        Assert (-not (Test-Path "$app\testforge.exe")) 'application still present'
        Assert (-not (Test-Path $uninstallKey)) 'still registered'
        Assert (-not (Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'TestForge'))) 'start menu group left behind'
        Assert (Test-Path "$env:TESTFORGE_HOME\testforge.db") 'data was removed'
    }
    Test-Case 'Install options: PATH entry and desktop icon are added and removed again' {
        Invoke-Setup $Setup @('/TASKS="addtopath,desktopicon"')
        Assert (([Environment]::GetEnvironmentVariable('Path', 'User') -split ';') -contains $app) 'PATH entry missing'
        Assert (Test-Path $desktopLink) 'desktop icon missing'
        Uninstall
        $after = [Environment]::GetEnvironmentVariable('Path', 'User')
        Assert (-not (($after -split ';') -contains $app)) 'PATH entry left behind'
        Assert ($after.TrimEnd(';') -eq "$originalPath".TrimEnd(';')) "PATH differs from before: $after"
        Assert ((Test-Path $desktopLink) -eq $hadDesktopLink) 'desktop icon left behind'
    }

    if ($Interactive) {
        Test-Case 'Interactive install through the wizard' {
            Add-Type -Namespace TfWin -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr l);
[DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr l);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
[DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
public delegate bool EnumProc(IntPtr h, IntPtr l);
public static System.Collections.Generic.List<IntPtr> Children(IntPtr parent) {
    var list = new System.Collections.Generic.List<IntPtr>();
    EnumChildWindows(parent, (h, l) => { list.Add(h); return true; }, IntPtr.Zero);
    return list;
}
public static System.Collections.Generic.List<IntPtr> Windows() {
    var list = new System.Collections.Generic.List<IntPtr>();
    EnumWindows((h, l) => { list.Add(h); return true; }, IntPtr.Zero);
    return list;
}
'@
            function Text($h) { $s = New-Object Text.StringBuilder 256; [void][TfWin.Native]::GetWindowText($h, $s, 256); $s.ToString() }
            $process = Start-Process $Setup -ArgumentList "/DIR=`"$app`"", '/NORESTART' -PassThru
            $seen = New-Object System.Collections.ArrayList
            $finished = $false
            for ($i = 0; $i -lt 120 -and -not $finished; $i++) {
                Start-Sleep -Milliseconds 700
                # The wizard runs in a child process of the setup stub.
                $ids = @($process.Id) + @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)" | ForEach-Object ProcessId)
                foreach ($window in [TfWin.Native]::Windows()) {
                    [uint32]$owner = 0; [void][TfWin.Native]::GetWindowThreadProcessId($window, [ref]$owner)
                    if ($owner -notin $ids -or -not [TfWin.Native]::IsWindowVisible($window)) { continue }
                    $children = @([TfWin.Native]::Children($window) | Where-Object { [TfWin.Native]::IsWindowVisible($_) -and [TfWin.Native]::IsWindowEnabled($_) })
                    $labels = @($children | ForEach-Object { Text $_ })
                    # "Start TestForge" on the last page is unticked so the test controls what runs.
                    $launch = $children | Where-Object { (Text $_) -like '*Start TestForge*' } | Select-Object -First 1
                    if ($launch) { [void][TfWin.Native]::SendMessage($launch, 0x00F1, [IntPtr]0, [IntPtr]0) }
                    foreach ($caption in '&Next', '&Next >', '&Install', '&Finish', 'OK') {
                        $button = $children | Where-Object { (Text $_) -eq $caption } | Select-Object -First 1
                        if ($button) {
                            [void]$seen.Add($caption)
                            [void][TfWin.Native]::PostMessage($button, 0x00F5, [IntPtr]0, [IntPtr]0)
                            if ($caption -eq '&Finish') { $finished = $true }
                            break
                        }
                    }
                }
            }
            if (-not $process.WaitForExit(30000)) { Stop-Process -Id $process.Id -Force; throw "the wizard did not finish; buttons seen: $($seen -join ', ')" }
            Assert ($finished -and (Test-Path "$app\testforge.exe")) "not installed; buttons seen: $($seen -join ', ')"
            Write-Host "      wizard buttons used: $(($seen | Select-Object -Unique) -join ', ')"
            Uninstall
        }
    }

    Test-Case 'Portable zip runs from a path with spaces and non-ASCII characters' {
        $portable = Join-Path $work 'portable 免安裝'
        Expand-Archive $Zip $portable
        Assert ((& "$portable\testforge.exe" --version) -eq $version) 'wrong version'
        $server = Start-Dashboard "$portable\testforge.exe"
        Stop-Dashboard $server
    }
} finally {
    if (Test-Path $uninstallKey) { try { Uninstall } catch { Write-Warning "Could not uninstall: $_" } }
    if ([Environment]::GetEnvironmentVariable('Path', 'User') -ne $originalPath) { [Environment]::SetEnvironmentVariable('Path', $originalPath, 'User') }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
$failed = @($results | Where-Object { $_.status -ne 'Passed' }).Count
if ($ResultFile) {
    $os = Get-CimInstance Win32_OperatingSystem
    [ordered]@{ version = $version; os = "$($os.Caption) $($os.Version)"; interactive = [bool]$Interactive; cases = @($results) } | ConvertTo-Json -Depth 4 | Set-Content $ResultFile -Encoding utf8
}
Write-Host "$($results.Count - $failed) passed, $failed failed"
exit [int]($failed -gt 0)
