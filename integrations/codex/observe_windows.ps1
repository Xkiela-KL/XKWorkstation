# Read-only Codex metadata adapter, intended for the existing Windows SSH account.
# Starts only a private metadata reader; never resumes threads or starts model turns.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$proc = $null
try {
    $exe = (Get-Command codex -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (-not $exe) {
        # Windows OpenSSH does not inherit the GUI application's PATH additions.
        $bin = Join-Path $env:USERPROFILE 'AppData\Local\OpenAI\Codex\bin'
        $exe = (Get-ChildItem -Path (Join-Path $bin '*\codex.exe') -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).FullName
    }
    if (-not $exe) { throw 'Installed Codex executable unavailable' }
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.Arguments = 'app-server --stdio'
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $proc = [System.Diagnostics.Process]::Start($info)
    $discard = $proc.StandardError.ReadToEndAsync()
    $deadline = [DateTime]::UtcNow.AddSeconds(18)
    function Read-Reply([int]$id, [string]$method, $parameters) {
        $request = @{id=$id; method=$method; params=$parameters} | ConvertTo-Json -Compress -Depth 8
        $proc.StandardInput.WriteLine($request)
        $proc.StandardInput.Flush()
        while ([DateTime]::UtcNow -lt $deadline) {
            $read = $proc.StandardOutput.ReadLineAsync()
            $remaining = [Math]::Max(1, [int]($deadline-[DateTime]::UtcNow).TotalMilliseconds)
            if (-not $read.Wait($remaining)) { throw 'Metadata timeout' }
            if ($null -eq $read.Result) { throw 'Metadata disconnected' }
            $reply = $read.Result | ConvertFrom-Json
            if ($reply.id -eq $id) {
                if ($reply.error) { throw 'Metadata request rejected' }
                return $reply.result
            }
        }
        throw 'Metadata timeout'
    }
    $null = Read-Reply 1 'initialize' @{clientInfo=@{name='xkworkstation_metadata';version='1.0.0'}}
    $proc.StandardInput.WriteLine('{"method":"initialized","params":{}}')
    $proc.StandardInput.Flush()
    $threads = New-Object 'System.Collections.Generic.List[object]'
    $cursor = $null
    for ($page=0; $page -lt 20; $page++) {
        $result = Read-Reply ($page+2) 'thread/list' @{limit=100;cursor=$cursor;sortKey='updated_at';useStateDbOnly=$true;sourceKinds=@('cli','vscode','exec','appServer','subAgent','subAgentReview','subAgentCompact','subAgentThreadSpawn','subAgentOther','unknown')}
        foreach($thread in $result.data) {
            $name = if($thread.name) {$thread.name} else {'Codex '+$thread.id.Substring(0,[Math]::Min(8,$thread.id.Length))}
            $threads.Add(@{id=$thread.id;name=$name;cwd=$thread.cwd;updatedAt=$thread.updatedAt;state='HistoryOnly'})
        }
        $cursor = $result.nextCursor
        if (-not $cursor) { break }
    }
    @{ok=$true;truncated=[bool]$cursor;threads=$threads.ToArray()} | ConvertTo-Json -Compress -Depth 5
} catch {
    @{ok=$false;truncated=$false;threads=@();error='Codex-Metadaten nicht erreichbar'} | ConvertTo-Json -Compress
} finally {
    if ($proc) {
        try { $proc.StandardInput.Close(); if (-not $proc.WaitForExit(2000)) {$proc.Kill();$proc.WaitForExit(2000) | Out-Null} } catch {}
        $proc.Dispose()
    }
}
