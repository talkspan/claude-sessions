# Claude Sessions: lists every saved Claude Code conversation on this PC and reopens the
# one you pick, with its history, in a new terminal.
#
#   claude-sessions            pick from a searchable window
#   claude-sessions -List      just print the list
#
# Conversations are read from %USERPROFILE%\.claude\projects (one .jsonl file each).
param([switch]$List)

$projects = Join-Path $env:USERPROFILE '.claude\projects'

function Get-Ago([datetime]$t) {
  $d = (Get-Date) - $t
  if ($d.TotalMinutes -lt 1) { return 'just now' }
  if ($d.TotalMinutes -lt 60) { return "$([int][math]::Floor($d.TotalMinutes)) min ago" }
  if ($d.TotalHours -lt 24) { return "$([int][math]::Floor($d.TotalHours)) h ago" }
  if ($d.TotalDays -lt 2) { return 'yesterday' }
  if ($d.TotalDays -lt 60) { return "$([int][math]::Floor($d.TotalDays)) days ago" }
  return "$([int][math]::Floor($d.TotalDays / 30)) months ago"
}

# A JSON string value (without its quotes) as plain text.
function Get-Text([string]$json) { try { ('"' + $json + '"') | ConvertFrom-Json } catch { $json } }

function Read-Session($file) {
  $title = ''; $custom = ''; $last = ''; $cwd = ''; $first = ''; $prompts = 0; $desktop = $false
  foreach ($line in [IO.File]::ReadLines($file.FullName)) {
    if ($line.StartsWith('{"type":"ai-title"')) { if ($line -match '"aiTitle":"((?:[^"\\]|\\.)*)"') { $title = $Matches[1] }; continue }
    if ($line.StartsWith('{"type":"custom-title"')) { if ($line -match '"customTitle":"((?:[^"\\]|\\.)*)"') { $custom = $Matches[1] }; continue }
    if ($line.StartsWith('{"type":"last-prompt"')) { $prompts++; if ($line -match '"lastPrompt":"((?:[^"\\]|\\.)*)"') { $last = $Matches[1] }; continue }
    if (-not $cwd -and $line.Contains('"cwd":"') -and $line -match '"cwd":"((?:[^"\\]|\\.)*)"') { $cwd = $Matches[1] }
    if (-not $first -and $line -match '"timestamp":"(\d{4}-[^"]+)"') { $first = $Matches[1] }
    if (-not $desktop -and $line.Contains('"entrypoint":"claude-desktop"')) { $desktop = $true }
  }
  $name = if ($custom) { Get-Text $custom } elseif ($title) { Get-Text $title } elseif ($last) { Get-Text $last } else { '(untitled)' }
  $folder = if ($cwd) { Get-Text $cwd } else { '' }
  $short = if ($folder -like '*\scratch-workspaces\*') { '(no folder)' } else { $folder -replace [regex]::Escape($env:USERPROFILE), '~' }
  $started = if ($first) { ([datetime]$first).ToLocalTime() } else { $file.CreationTime }
  [pscustomobject]@{
    'Last opened' = $file.LastWriteTime.ToString('yyyy-MM-dd HH:mm')
    'How long ago' = Get-Ago $file.LastWriteTime
    'Conversation' = $name
    'Last thing you asked' = (Get-Text $last) -replace '\s+', ' '
    'Folder' = $short
    'Started' = $started.ToString('yyyy-MM-dd HH:mm')
    'Size' = '{0:N1} MB' -f ($file.Length / 1MB)
    'From' = if ($desktop) { 'Desktop app' } else { 'Terminal' }
    'Id' = $file.BaseName
    'Path' = $folder
  }
}

$files = Get-ChildItem -Path (Join-Path $projects '*\*.jsonl') -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending
if (-not $files) { Write-Host "No saved Claude conversations found in $projects"; exit }
$sessions = foreach ($f in $files) { Read-Session $f }

if ($List) { $sessions | Format-Table 'Last opened', 'How long ago', 'Conversation', 'Folder', 'From' -AutoSize; exit }

$pick = $sessions | Out-GridView -Title "Claude Sessions - $($sessions.Count) conversations, newest first. Pick one and press OK to reopen it." -OutputMode Single
if (-not $pick) { exit }

# Claude finds a conversation by the folder it was started in, so reopen it from there.
$dir = $pick.Path
if (-not $dir -or -not (Test-Path $dir)) {
  Add-Type -AssemblyName System.Windows.Forms
  [void][System.Windows.Forms.MessageBox]::Show("The folder this conversation was started in no longer exists:`n`n$dir`n`nClaude can only reopen a conversation from its original folder.", 'Claude Sessions')
  exit
}
$claude = (Get-Command claude -ErrorAction SilentlyContinue).Source
if (-not $claude) { $claude = 'claude' }
$tabTitle = ($pick.Conversation -replace '[";]', '')
if ($tabTitle.Length -gt 40) { $tabTitle = $tabTitle.Substring(0, 40) }
if (Get-Command wt -ErrorAction SilentlyContinue) {
  Start-Process wt -ArgumentList "-d `"$dir`" --title `"$tabTitle`" cmd /k `"`"$claude`" --resume $($pick.Id)`""
} else {
  Start-Process cmd -WorkingDirectory $dir -ArgumentList "/k `"`"$claude`" --resume $($pick.Id)`""
}
