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
    word's number in the list (comment lines not counted), never the word, so a public CI log does not spell it out.
  The word "Deskcheck" and the link deskcheck.pro are allowed only in NOTICE, README.md, Directory.Build.props and
  this script.
  In a git repository it also reads every commit message, every ref name (branches, remote branches, tags), every
  tag message and tagger, every author and committer name, and every line any commit ever added (merges included),
  with both sets of patterns. With -Authors (on the maintainers' own machine, not in CI: a contributor's commit has
  its own author), every author, committer and tagger must be "Deskcheck" with a GitHub noreply address.
  Prints "privacy: clean" and exits 0, or prints one "where: match" per hit and exits 1.
#>
param([string]$Root = (Split-Path -Parent $PSScriptRoot), [switch]$Authors)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path $Root).Path
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)   # git's output (paths, messages, diffs) is UTF-8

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
function Find-Hits([string]$text, [string]$where, [bool]$withGeneric = $true) {
    if ($withGeneric) { foreach ($m in [regex]::Matches($text, $generic, 'IgnoreCase')) { $hits.Add("${where}: $($m.Value)") } }
    foreach ($i in (Get-WordIndex $text)) { $hits.Add("${where}: private word #$i") }
}
function Test-Identity([string]$who, [string]$what) {
    # who: "Name <email>"; a private word in it is a hit always, a non-Deskcheck identity only with -Authors
    foreach ($i in (Get-WordIndex $who)) { $hits.Add("${what}: private word #$i") }
    if ($Authors -and $who -notmatch '^Deskcheck <[0-9]+\+[A-Za-z0-9-]+@users\.noreply\.github\.com>$') { $hits.Add("${what}: $who") }
}
function Invoke-Git { $out = & git -C $Root -c core.quotepath=off @args; if ($LASTEXITCODE) { throw "git $args failed in $Root" }; $out }

# --- files and file names
if ($isGit) {
    $rels = @((Invoke-Git ls-files -z -co --exclude-standard) -join "`n" -split "`0" | Where-Object { $_ })
} else {
    $rels = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force |
        ForEach-Object { $_.FullName.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/') } |
        Where-Object { $_ -ne $wordFile -and $_ -notmatch '(^|/)(\.git|\.vs|bin|obj|TestResults|publish)(/|$)' })
}
$fileNo = 0
foreach ($rel in $rels) {
    $fileNo++
    $path = Join-Path $Root $rel
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $hits.Add("file not found (git lists it): file #$fileNo"); continue }
    # a file whose name holds a private word is named by its number only
    $nameWords = @(Get-WordIndex $rel)
    $label = if ($nameWords.Count) { "file #$fileNo" } else { $rel }
    foreach ($i in $nameWords) { $hits.Add("file name of file #${fileNo}: private word #$i") }
    foreach ($m in [regex]::Matches($rel, $generic, 'IgnoreCase')) { $hits.Add("file name ${label}: $($m.Value)") }
    $n = 0
    foreach ($line in [IO.File]::ReadAllLines($path)) {
        $n++
        Find-Hits $line "${label}:${n}" ($rel -ne $self)   # the gate's own generic patterns would match themselves
        if ($brandAllowed -notcontains $rel) {
            foreach ($m in [regex]::Matches($line, $brand, 'IgnoreCase')) { $hits.Add("${label}:${n}: $($m.Value)") }
        }
    }
}

# --- git metadata and history
if ($isGit) {
    foreach ($ref in (Invoke-Git for-each-ref --format='%(refname)')) { Find-Hits $ref "ref $ref" }
    foreach ($w in (Invoke-Git log --all --format='%an <%ae>%n%cn <%ce>' | Sort-Object -Unique)) { Test-Identity $w 'commit identity' }
    foreach ($t in (Invoke-Git for-each-ref refs/tags --format='%(objecttype) %(refname:short)|%(taggername) %(taggeremail)')) {
        if ($t.StartsWith('tag ')) { $name, $who = $t.Substring(4) -split '\|', 2; Test-Identity $who "tagger of $name" }
    }
    Find-Hits ((Invoke-Git log --all --format='%B') -join "`n") 'git log message'
    Find-Hits ((Invoke-Git for-each-ref refs/tags --format='%(contents)') -join "`n") 'git tag message'
    # every line any commit ever added: text removed from the tree still sits in the history
    $commit = ''; $file = ''
    foreach ($line in (Invoke-Git log --all -m -p --format='commit %h' --no-color --no-ext-diff)) {
        if ($line.StartsWith('commit ')) { $commit = $line.Substring(7); continue }
        if ($line.StartsWith('+++ ')) { $file = $line -replace '^\+\+\+ (b/)?', ''; continue }
        if ($line.StartsWith('+')) { Find-Hits $line.Substring(1) "git history $commit" ($file -ne $self) }
    }
}

if ($hits.Count -eq 0) { 'privacy: clean'; exit 0 }
$hits | Sort-Object -Unique
exit 1
