<#
.SYNOPSIS
  Fails when a file, a file name or the commit metadata holds a private string: ticket numbers, local paths, and
  the words of a private list that is not part of the repository.
.DESCRIPTION
  Reads the files git tracks or would track (tracked + untracked, minus .gitignore), or every file under -Root when
  -Root is not a git repository. Two sets of patterns:
  - generic ones, written below (ticket-like numbers, user and work folders in local paths, chat links);
  - private words, one regex per line (a hit names the word's number in the list, not the word), from tools/privacy-words.local.txt (ignored by git, so it never lands in a
    commit) and from the environment variable PRIVACY_WORDS (one per line or separated by |; a CI secret).
  The word "Deskcheck" and the link deskcheck.pro are allowed only in NOTICE, README.md, Directory.Build.props and
  this script.
  In a git repository every commit message and tag message is read too, and every line any commit ever added is
  read for the private words. With -Authors (for the maintainers' own
  machine, not CI), the author and committer of every commit must be "Deskcheck" with a GitHub noreply address.
  Prints "privacy: clean" and exits 0, or prints one "file:line: match" per hit and exits 1.
#>
param([string]$Root = (Split-Path -Parent $PSScriptRoot), [switch]$Authors)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path $Root).Path

$generic = @(
    '\bQ[0-9]{3}\b'                                # ticket numbers
    '\bADR-[0-9]'                                  # decision records
    '\b[0-9]{3}-F[0-9]+\b'                         # review finding ids
    '\b[A-Za-z]:[\\/]+(Users|Work)\b'              # local paths, either slash
    '(^|[\s''"(=])/[a-z]/(Users|Work)/'            # the same in a POSIX shell
    'claude\.ai/'                                  # chat and session links
    'Claude-Session'
    '(?-i:\bOwner\b)'                              # an internal role word (the license's "owner" is lower case)
) -join '|'

$words = New-Object System.Collections.Generic.List[string]
$local = Join-Path $Root 'tools/privacy-words.local.txt'
if (Test-Path $local) { $words.AddRange([string[]](Get-Content $local -Encoding utf8)) }
if ($env:PRIVACY_WORDS) { $words.AddRange([string[]]($env:PRIVACY_WORDS -split '[\r\n|]+')) }
$words = @($words | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
$private = if ($words.Count) { ($words | ForEach-Object { "(?:$_)" }) -join '|' } else { $null }
# a hit on a private word names the word's number, never the word: a public CI log must not spell it out
function Get-WordHits([string]$text, [string]$where) {
    if (-not $private -or -not [regex]::IsMatch($text, $private, 'IgnoreCase')) { return }
    for ($i = 0; $i -lt $words.Count; $i++) {
        if ([regex]::IsMatch($text, $words[$i], 'IgnoreCase')) { $hits.Add("${where}: private word #$($i + 1)") }
    }
}
if (-not $private) { 'privacy: no private word list (tools/privacy-words.local.txt or PRIVACY_WORDS); generic patterns only' }

$brand = 'deskcheck'
$brandAllowed = @('NOTICE', 'README.md', 'Directory.Build.props', 'tools/Test-Privacy.ps1')
$self = 'tools/Test-Privacy.ps1'
$isGit = Test-Path (Join-Path $Root '.git')

$hits = New-Object System.Collections.Generic.List[string]
function Find-Hits([string]$text, [string]$where, [bool]$withGeneric) {
    if ($withGeneric) { foreach ($m in [regex]::Matches($text, $generic, 'IgnoreCase')) { $hits.Add("${where}: $($m.Value)") } }
    Get-WordHits $text $where
}

if ($isGit) {
    $rels = @(& git -C $Root ls-files -co --exclude-standard)
    if ($LASTEXITCODE) { throw "git ls-files failed in $Root" }
} else {
    $rels = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force |
        ForEach-Object { $_.FullName.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/') } |
        Where-Object { $_ -notmatch '(^|/)(\.git|\.vs|bin|obj|TestResults|publish)(/|$)' })
}

foreach ($rel in $rels) {
    $path = Join-Path $Root $rel
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }   # deleted in the work tree
    Find-Hits $rel "file name $rel" $true
    $isSelf = $rel -eq $self                       # its own generic patterns would match themselves
    $n = 0
    foreach ($line in [IO.File]::ReadAllLines($path)) {
        $n++
        Find-Hits $line "${rel}:${n}" (-not $isSelf)
        if ($brandAllowed -notcontains $rel) {
            foreach ($m in [regex]::Matches($line, $brand, 'IgnoreCase')) { $hits.Add("${rel}:${n}: $($m.Value)") }
        }
    }
}

if ($isGit) {
    if ($Authors) {
        foreach ($w in (& git -C $Root log --all --format='%an <%ae> | %cn <%ce>' | Sort-Object -Unique)) {
            foreach ($side in ($w -split ' \| ')) {
                if ($side -notmatch '^Deskcheck <[0-9]+\+[A-Za-z0-9-]+@users\.noreply\.github\.com>$') { $hits.Add("git log: $side") }
            }
        }
    }
    $msg = (& git -C $Root log --all --format='%B') -join "`n"
    Find-Hits $msg 'git log message' $true
    $tags = (& git -C $Root for-each-ref refs/tags --format='%(refname:short) %(contents)') -join "`n"
    Find-Hits $tags 'git tag' $true
    if ($private) {
        # every line any commit ever added: a word removed from the tree still sits in the history
        $added = & git -C $Root log --all -p --format='commit %h' --no-color --no-ext-diff
        $commit = ''
        foreach ($line in $added) {
            if ($line.StartsWith('commit ')) { $commit = $line.Substring(7); continue }
            if (-not $line.StartsWith('+') -or $line.StartsWith('+++')) { continue }
            Get-WordHits $line "git history ${commit}"
        }
    }
}

if ($hits.Count -eq 0) { 'privacy: clean'; exit 0 }
$hits
exit 1
