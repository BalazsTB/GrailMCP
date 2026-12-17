# Publish both runnable Windows applications and keep the installed paths stable.
[CmdletBinding()]
param(
    [switch] $NoRestore,
    [switch] $Restart
)

$ErrorActionPreference = 'Stop'
$repo = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$build = Join-Path $repo 'build'
$artifacts = Join-Path $repo 'artifacts'
$latest = Join-Path $repo 'publish'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$stage = Join-Path $artifacts "grail-staging-$stamp"
$backup = Join-Path $artifacts "grail-previous-$stamp"
$apps = [ordered]@{
    'Grail.MCP' = 'Grail MCP Server'
    'Grail.MCP.Dashboard' = 'Grail Dashboard'
}

# Do not redirect a publish through a junction, or replace a directory we do not own.
foreach ($folder in @($build, $artifacts, $latest)) {
    if (Test-Path -LiteralPath $folder) {
        $item = Get-Item -LiteralPath $folder -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a local output directory at $folder."
        }
    }
}
if (Test-Path -LiteralPath $latest) {
    foreach ($item in Get-ChildItem -LiteralPath $latest -Force) {
        if (!$item.PSIsContainer -or !$apps.Contains($item.Name) -or
            !(Test-Path -LiteralPath (Join-Path $item.FullName "$($item.Name).exe") -PathType Leaf)) {
            throw "Unexpected entry in publish: $($item.FullName). Move it aside before publishing."
        }
    }
    if (Get-ChildItem -LiteralPath $latest -Force -Recurse -Attributes ReparsePoint) {
        throw 'The current publish directory contains links. Check its contents before replacing it.'
    }
    foreach ($process in Get-Process -Name Grail.MCP,Grail.MCP.Dashboard -ErrorAction SilentlyContinue) {
        if ($process.Path -and $process.Path.StartsWith("$latest\", [StringComparison]::OrdinalIgnoreCase)) {
            if ($Restart -and $process.ProcessName -eq 'Grail.MCP') { continue }
            throw "Close $($process.Path) before publishing."
        }
    }
}

[IO.Directory]::CreateDirectory($build) | Out-Null
[IO.Directory]::CreateDirectory($artifacts) | Out-Null
New-Item -ItemType Directory -Path $stage | Out-Null
foreach ($app in $apps.Keys) {
    $project = Join-Path $repo "$app\$app.csproj"
    $output = Join-Path $stage $app
    $options = @('publish', $project, '-c', 'Release', '--no-self-contained', '-o', $output,
        '-p:UseAppHost=true', '-p:DebugType=None', '-p:DebugSymbols=false', '--nologo')
    if ($NoRestore) { $options += '--no-restore' }
    & dotnet @options
    if ($LASTEXITCODE -ne 0) { throw "Could not publish $app. Previous build retained." }
    foreach ($extension in @('exe', 'dll', 'deps.json', 'runtimeconfig.json')) {
        if (!(Test-Path -LiteralPath (Join-Path $output "$app.$extension") -PathType Leaf)) {
            throw "Missing $app.$extension in the new build."
        }
    }
}
if (!(Test-Path -LiteralPath (Join-Path $stage 'Grail.MCP\BuildHost-netcore\Microsoft.CodeAnalysis.Workspaces.MSBuild.BuildHost.dll'))) {
    throw 'The published server is missing the Roslyn build host.'
}

if ($Restart) {
    $task = Get-ScheduledTask -TaskPath '\' -TaskName 'Grail.MCP'
    $exe = Join-Path $latest 'Grail.MCP\Grail.MCP.exe'
    if ($task.Actions.Execute -ne $exe) { throw 'The Grail.MCP task belongs to another installation.' }
    $useTask = $task.State -eq 'Running'
    # Use the shared control client from bin so neither publish directory is locked.
    Add-Type -LiteralPath (Join-Path $repo 'Grail.MCP.Control\bin\Release\net10.0\Grail.MCP.Control.dll')
    $channel = [Grail.MCP.Control.ControlChannel]::new('Grail.MCP.Control.v1')
    $token = [Threading.CancellationToken]::None
    $current = $channel.RequestAsync([guid]::Empty, $token).GetAwaiter().GetResult()
    if (!$current -or $current.Stopping) { throw 'The server control channel is unavailable.' }
    $server = Get-Process -Id $current.Pid
    if ($server.Path -ne $exe) { throw 'The running process is from a different installation.' }
    $response = $channel.RequestAsync($current.Instance, $token).GetAwaiter().GetResult()
    if (!$response.Stopping -or $response.Instance -ne $current.Instance -or !$server.WaitForExit(120000)) {
        throw 'Could not confirm graceful shutdown. Published files were left in place.'
    }
    Write-Output "Gracefully stopped server $($current.Pid)."
}

# Switch the complete pair together. Keep the previous binaries outside the launch folder.
try {
    if (Test-Path -LiteralPath $latest) {
        Move-Item -LiteralPath $latest -Destination $backup
    }
    Move-Item -LiteralPath $stage -Destination $latest
} catch {
    if ((Test-Path -LiteralPath $backup) -and !(Test-Path -LiteralPath $latest)) {
        Move-Item -LiteralPath $backup -Destination $latest
    }
    throw
} finally {
    if ($Restart) {
        if ($useTask) {
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-ScheduledTask -TaskPath '\' -TaskName 'Grail.MCP').State -eq 'Running' -and (Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 200
            }
            Start-ScheduledTask -TaskPath '\' -TaskName 'Grail.MCP'
        } else {
            Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -WindowStyle Hidden
        }
        $deadline = (Get-Date).AddSeconds(45)
        do {
            Start-Sleep -Milliseconds 500
            $replacement = $channel.RequestAsync([guid]::Empty, $token).GetAwaiter().GetResult()
        } until ($replacement -or (Get-Date) -ge $deadline)
        if (!$replacement -or $replacement.Instance -eq $current.Instance -or
            (Get-Process -Id $replacement.Pid).Path -ne $exe) {
            throw "Grail did not confirm the restart. Check Task Scheduler or start $exe directly."
        }
        Write-Output "Server started with PID $($replacement.Pid)."
    }
}

$shell = New-Object -ComObject WScript.Shell
foreach ($app in $apps.Keys) {
    $target = Join-Path $latest "$app\$app.exe"
    $shortcut = $shell.CreateShortcut((Join-Path $build "$($apps[$app]).lnk"))
    $shortcut.TargetPath = $target
    $shortcut.WorkingDirectory = Split-Path -Parent $target
    $shortcut.IconLocation = "$target,0"
    $shortcut.Description = "Run the latest Release build of $app"
    $shortcut.Save()
    Write-Output $target
}
