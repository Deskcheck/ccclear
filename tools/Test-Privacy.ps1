<#
.SYNOPSIS
  Fails when a file, a file name or the git metadata holds a private string: ticket numbers, local paths, and the
  words of a private list that is not part of the repository.
.DESCRIPTION
  Reads the files git tracks or would track (tracked + untracked, minus .gitignore), or every file under -Root when
  -Root is not a git repository. Two sets of patterns:
  - generic ones, written below (ticket-like numbers, user and work folders in local paths, chat links);
  - private words, one regex per line, from tools/privacy-words.local.txt (ignored by git, so it never lands in a
    commit) and from the environment variable PRIVACY_WORDS (one regex per line; a CI secret). A hit names the
    word's number in the list (comment lines not counted), never the word, and never a name that holds the word,
    so a public CI log does not spell it out.
  The word "Deskcheck" and the link deskcheck.pro are allowed only in NOTICE, README.md, Directory.Build.props and
  this script.
  In a git repository it also reads, with both sets of patterns: every file content (blob) and every path that any
  commit reachable from a ref holds (so text or a file name that was later removed or renamed is still found, and
  binary and UTF-16 files are read too), every commit message, ref name (branches, remote branches, tags), tag
  message and tagger, and every author and committer name. With -Authors (on the maintainers' own machine, not in
  CI: a contributor's commit has its own author), every author, committer and tagger must be "Deskcheck" with a
  GitHub noreply address.
  Prints "privacy: clean" and exits 0, or prints one "where: match" per hit and exits 1.
#>
param([string]$Root = (Split-Path -Parent $PSScriptRoot), [switch]$Authors)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path $Root).Path
$callerEncoding = [Console]::OutputEncoding
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)   # git's output (paths, messages) is UTF-8

# generic patterns: this block is the only text of this script the generic patterns do not read
$generic = @(
    '\bQ[0-9]{3,}\b'                               # ticket numbers
    '\bADR-[0-9]'                                  # decision records
    '\b[0-9]{3}-F[0-9]+\b'                         # review finding ids
    '\b[A-Za-z]:[\\/]+(Users|Work)\b'              # local paths, either slash
    '(^|[^A-Za-z0-9])/(mnt/)?[a-z]/(Users|Work)/'  # the same in a POSIX shell or WSL
    'claude\.ai/'                                  # chat and session links
    'Claude-Session'
    '(?-i:\bOwner\b)'                              # an internal role word (the license's "owner" is lower case)
) -join '|'
# end of generic patterns

$self = 'tools/Test-Privacy.ps1'
$wordFile = 'tools/privacy-words.local.txt'
$words = New-Object System.Collections.Generic.List[string]
$local = Join-Path $Root $wordFile
if (Test-Path $local) { $words.AddRange([string[]]@(Get-Content $local -Encoding utf8)) }
if ($env:PRIVACY_WORDS) { $words.AddRange([string[]]@($env:PRIVACY_WORDS -split '\r?\n')) }
$words = @($words | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
$private = if ($words.Count) { ($words | ForEach-Object { "(?:$_)" }) -join '|' } else { $null }
if (-not $private) { "privacy: no private word list ($wordFile or PRIVACY_WORDS); generic patterns only" }

$brand = 'deskcheck'
$brandAllowed = @('NOTICE', 'README.md', 'Directory.Build.props', $self)
$isGit = Test-Path (Join-Path $Root '.git')
$hits = New-Object System.Collections.Generic.List[string]

function Get-WordIndex([string]$text) {
    if (-not $private -or -not [regex]::IsMatch($text, $private, 'IgnoreCase')) { return @() }
    @(for ($i = 0; $i -lt $words.Count; $i++) { if ([regex]::IsMatch($text, $words[$i], 'IgnoreCase')) { $i + 1 } })
}
# a name (path, ref, identity) that holds a private word is shown as "<kind> #<n>", else as itself
$nameNo = @{}
function Get-Label([string]$name, [string]$kind) {
    $found = @(Get-WordIndex $name)
    if (-not $found.Count) { return $name }
    if (-not $nameNo.ContainsKey($name)) { $nameNo[$name] = $nameNo.Count + 1 }
    foreach ($i in $found) { $hits.Add("$kind #$($nameNo[$name]): private word #$i") }
    "$kind #$($nameNo[$name])"
}
function Find-Hits([string]$text, [string]$where, [bool]$withGeneric = $true) {
    if ($withGeneric) { foreach ($m in [regex]::Matches($text, $generic, 'IgnoreCase')) { $hits.Add("${where}: $($m.Value)") } }
    foreach ($i in (Get-WordIndex $text)) { $hits.Add("${where}: private word #$i") }
}
# a file's text, line by line; in this script the generic block is blanked for the generic patterns only
function Find-TextHits([string]$text, [string]$rel, [string]$label) {
    $lines = $text -split '\r?\n'
    $inBlock = $false
    for ($n = 1; $n -le $lines.Count; $n++) {
        $line = $lines[$n - 1]
        if ($rel -eq $self -and $line.StartsWith('$generic = @(')) { $inBlock = $true }
        Find-Hits $line "${label}:${n}" (-not $inBlock)
        if ($inBlock -and $line.StartsWith(') -join')) { $inBlock = $false }
        if ($brandAllowed -notcontains $rel) {
            foreach ($m in [regex]::Matches($line, $brand, 'IgnoreCase')) { $hits.Add("${label}:${n}: $($m.Value)") }
        }
    }
}
function Find-NameHits([string]$name, [string]$kind) {
    $label = Get-Label $name $kind
    foreach ($m in [regex]::Matches($name, $generic, 'IgnoreCase')) { $hits.Add("${kind} ${label}: $($m.Value)") }
    $label
}
function Test-Identity([string]$who, [string]$what) {
    # who: "Name <email>"; a private word in it is a hit always, a non-Deskcheck identity only with -Authors
    $label = Get-Label $who 'identity'
    if ($Authors -and $who -notmatch '^Deskcheck <[0-9]+\+[A-Za-z0-9-]+@users\.noreply\.github\.com>$') { $hits.Add("${what}: $label") }
}
function Invoke-Git { $out = & git -C $Root -c core.quotepath=off @args; if ($LASTEXITCODE) { throw "git $args failed in $Root" }; $out }
function Read-Bytes([byte[]]$bytes) {
    # by BOM: UTF-16 and UTF-8 files are read as text; anything else as UTF-8 (binary bytes become U+FFFD)
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) { return [Text.Encoding]::Unicode.GetString($bytes, 2, $bytes.Length - 2) }
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF) { return [Text.Encoding]::BigEndianUnicode.GetString($bytes, 2, $bytes.Length - 2) }
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { return [Text.Encoding]::UTF8.GetString($bytes, 3, $bytes.Length - 3) }
    [Text.Encoding]::UTF8.GetString($bytes)
}

try {
    # --- files and file names in the work tree
    if ($isGit) {
        $rels = @((Invoke-Git ls-files -z -co --exclude-standard) -join "`n" -split "`0" | Where-Object { $_ })
    } else {
        $rels = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force |
            ForEach-Object { $_.FullName.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/') } |
            Where-Object { $_ -ne $wordFile -and $_ -notmatch '(^|/)(\.git|\.vs|bin|obj|TestResults|publish)(/|$)' })
    }
    foreach ($rel in $rels) {
        $path = Join-Path $Root $rel
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }   # deleted, not committed yet: its blob is read below
        $label = Find-NameHits $rel 'file'
        Find-TextHits (Read-Bytes ([IO.File]::ReadAllBytes($path))) $rel $label
    }

    # --- git metadata, and every blob and path in the history
    if ($isGit) {
        foreach ($ref in (Invoke-Git for-each-ref --format='%(refname)')) { [void](Find-NameHits $ref 'ref') }
        foreach ($w in (Invoke-Git log --all --format='%an <%ae>%n%cn <%ce>' | Sort-Object -Unique)) { Test-Identity $w 'commit identity' }
        foreach ($t in (Invoke-Git for-each-ref refs/tags --format='%(objecttype)|%(refname:short)|%(taggername) %(taggeremail)')) {
            $type, $name, $who = $t -split '\|', 3
            if ($type -eq 'tag') { Test-Identity $who "tagger of $(Get-Label $name 'ref')" }
        }
        Find-Hits ((Invoke-Git log --all --format='%B') -join "`n") 'git log message'
        Find-Hits ((Invoke-Git for-each-ref refs/tags --format='%(contents)') -join "`n") 'git tag message'

        # rev-list names each object once, by one path; every path of every commit comes from ls-tree
        $objects = @{}   # sha -> a path it was seen at
        foreach ($line in (Invoke-Git rev-list --all --objects)) {
            $sha, $p = $line -split ' ', 2
            if ($p -and -not $objects.ContainsKey($sha)) { $objects[$sha] = $p }
        }
        $paths = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($c in (Invoke-Git rev-list --all)) {
            foreach ($p in ((Invoke-Git ls-tree -r -t -z --name-only $c) -join "`n" -split "`0")) { if ($p) { [void]$paths.Add($p) } }
        }
        foreach ($p in ($paths | Sort-Object)) { [void](Find-NameHits $p 'history path') }

        $psi = New-Object Diagnostics.ProcessStartInfo 'git', "-C `"$Root`" cat-file --batch"
        $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
        $git = [Diagnostics.Process]::Start($psi)
        $in = $git.StandardInput.BaseStream; $out = $git.StandardOutput.BaseStream   # raw bytes, no code page
        # Windows PowerShell may put a BOM in front of the first line it sends: send an empty line first and drop
        # git's one-line "missing" answer to it (with or without the BOM)
        $in.WriteByte(10); $in.Flush()
        while (($b = $out.ReadByte()) -ne 10) { if ($b -lt 0) { throw 'git cat-file ended early' } }
        foreach ($sha in $objects.Keys) {
            $ask = [Text.Encoding]::ASCII.GetBytes("$sha`n"); $in.Write($ask, 0, $ask.Length); $in.Flush()
            $header = New-Object Text.StringBuilder
            while (($b = $out.ReadByte()) -ne 10) { if ($b -lt 0) { throw 'git cat-file ended early' }; [void]$header.Append([char]$b) }
            $type, $size = ($header.ToString() -split ' ')[1, 2]
            if ($type -eq 'missing' -or -not $size) { throw "git cat-file: $header" }
            $bytes = New-Object byte[] ([int]$size)
            $read = 0; while ($read -lt $bytes.Length) { $k = $out.Read($bytes, $read, $bytes.Length - $read); if ($k -le 0) { throw 'git cat-file ended early' }; $read += $k }
            [void]$out.ReadByte()   # the newline after the object
            if ($type -ne 'blob') { continue }
            $rel = $objects[$sha]
            Find-TextHits (Read-Bytes $bytes) $rel "git blob $($sha.Substring(0, 7)) ($(Get-Label $rel 'history path'))"
        }
        $in.Close(); $git.WaitForExit()
    }
} finally {
    [Console]::OutputEncoding = $callerEncoding
}

if ($hits.Count -eq 0) { 'privacy: clean'; exit 0 }
$hits | Sort-Object -Unique
exit 1
