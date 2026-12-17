# Registers the published server for this user's Windows sign-in and starts it immediately.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SolutionPath,
    [string] $NotesPath,
    [string] $ExecutablePath = (Join-Path $PSScriptRoot '..\publish\Grail.MCP\Grail.MCP.exe')
)

$ErrorActionPreference = 'Stop'
$executable = Get-Item -LiteralPath $ExecutablePath
$solution = Get-Item -LiteralPath $SolutionPath
if ($executable.PSIsContainer -or $executable.Name -ne 'Grail.MCP.exe') {
    throw 'ExecutablePath must point to the published Grail.MCP.exe.'
}
if ($solution.PSIsContainer -or $solution.Extension -notin '.sln', '.slnx', '.csproj') {
    throw 'SolutionPath must point to a .csproj, .sln or .slnx file.'
}

$directory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Grail.MCP'
[IO.Directory]::CreateDirectory($directory) | Out-Null
$settingsFile = Join-Path $directory 'settings.json'
$editLock = [IO.FileStream]::new("$settingsFile.lock", [IO.FileMode]::OpenOrCreate,
    [IO.FileAccess]::Write, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
$temporary = Join-Path $directory ([IO.Path]::GetRandomFileName())
try {
    $settings = if (Test-Path -LiteralPath $settingsFile) {
        Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    } else {
        [pscustomobject]@{}
    }
    $settings | Add-Member -NotePropertyName BASE_LIBRARY_SOLUTION -NotePropertyValue $solution.FullName -Force
    if ($PSBoundParameters.ContainsKey('NotesPath')) {
        $settings | Add-Member -NotePropertyName BASE_LIBRARY_NOTES -NotePropertyValue $NotesPath -Force
    }
    [IO.File]::WriteAllText($temporary, ($settings | ConvertTo-Json -Depth 32))
    if ([IO.File]::Exists($settingsFile)) {
        [IO.File]::Replace($temporary, $settingsFile, [System.Management.Automation.Language.NullString]::Value)
    } else {
        [IO.File]::Move($temporary, $settingsFile)
    }
} finally {
    try { [IO.File]::Delete($temporary) } finally { $editLock.Dispose() }
}

$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $executable.FullName -WorkingDirectory $executable.DirectoryName
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $account
$principal = New-ScheduledTaskPrincipal -UserId $account -LogonType Interactive -RunLevel Limited
$options = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 5 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName 'Grail.MCP' -Action $action -Trigger $trigger -Principal $principal -Settings $options -Force | Out-Null
Start-ScheduledTask -TaskName 'Grail.MCP'
Write-Output "Grail.MCP startup is registered for $account. Settings: $settingsFile"
