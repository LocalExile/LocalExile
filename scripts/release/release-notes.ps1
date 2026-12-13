# Writes a release's notes from the commits since the last tag (Agents/docs/dev/releases.md): Conventional Commit subjects
# by type, the others under Other, then the contributors by GitHub login. It prints the bump the commits suggest.
# It only suggests: the release's version is always the one the person starting it typed.
#   -Version <x.y.z[-pre]> -Output <file> [-Head <commit>]     needs an authenticated gh
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Output, [string]$Head = 'HEAD')

$ErrorActionPreference = 'Stop'
$repository = 'LocalExile/LocalExile'
# Neither bots nor agents' own identities are contributors to credit.
$notPeople = 'opencode', 'LocalExile Agent', 'LocalExile', 'Claude', 'github-actions'

$previous = @(git tag --list 'v*' --sort=-v:refname --merged $Head) | Select-Object -First 1
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("For the Path of Exile **3.29.3c** or **3.29.3d** client. Download your system's zip below and extract it. On Windows (``-win-x64``), run ``LocalExile.exe``; nothing else to install. On 64-bit Linux (``-linux-x64``), run ``./LocalExile``; it needs umu-launcher and Python 3.")
$lines.Add('**Always start the game with `LocalExile.exe` (`./LocalExile` on Linux):** any other way can update the client, which breaks the setup.')
$lines.Add('')
$lines.Add('## Highlights')
$lines.Add('')
$lines.Add('<!-- The person publishing writes these. -->')
$lines.Add('')

# Rows of login, account type, name, by tabs: "@login" for a person's account, the name when there is no account.
function Get-People($rows) {
    foreach ($row in $rows) {
        $login, $type, $person = "$row" -split "`t"
        if ($login -and $type -eq 'User' -and $login -notin $notPeople) { "@$login" }
        elseif (-not $login -and $person -and $person -notin $notPeople) { $person }
    }
}

function Add-Contributors($names) {
    $lines.Add('## Contributors')
    $lines.Add('')
    $lines.Add((($names | Sort-Object -Unique) -join ', '))
    $lines.Add('')
}

if (-not $previous) {
    # The first release has no range to list: its whole history is the project's start.
    $lines.Add('The first release.')
    $lines.Add('')
    # No quotes in a --jq: Windows PowerShell strips them from a native command's arguments.
    $rows = gh api "repos/$repository/contributors" --paginate --jq '.[] | [.login, .type, .login] | @tsv'
    if ($LASTEXITCODE -ne 0) { throw 'gh api contributors failed' }
    Add-Contributors @(Get-People $rows)
    Write-Host 'first release: no bump to suggest'
}
else {
    $titles = [ordered]@{ feat = 'Features'; fix = 'Fixes'; perf = 'Performance'; docs = 'Documentation'; refactor = 'Refactoring'; other = 'Other' }
    $bump = 'patch'
    $maxSectionChars = 100000

    function Group-Entries([string[]]$gitArgs, [bool]$firstParent) {
        $groups = @{}
        $foundBump = 'patch'
        # %x1f and %x1e: neither is in a subject, and a body can break a line.
        $log = (git @gitArgs) -join "`n"
        if ($LASTEXITCODE -ne 0) { throw 'git log failed' }
        foreach ($commit in $log -split [char]0x1e) {
            $parts = $commit.Trim() -split [char]0x1f
            if ($parts.Count -lt 2) { continue }
            $sha, $subject, $body = $parts
            $ref = $sha
            if ($firstParent -and $subject -match '^Merge pull request #(?<pr>\d+) from ') {
                $ref = "#$($Matches.pr)"
                $bodyLines = @("$body" -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
                if ($bodyLines.Count -gt 0) { $subject = $bodyLines[0] }
            }
            $type = 'other'
            if ($subject -match '^(?<type>[a-z]+)(\([^)]+\))?(?<breaking>!)?:\s*(?<text>.+)$') {
                $text = $Matches.text
                $breaking = $Matches.breaking -or "$body" -match '(?m)^BREAKING CHANGE:'
                if ($titles.Contains($Matches.type) -and $Matches.type -ne 'other') { $type = $Matches.type } elseif ($Matches.type -in 'chore', 'ci', 'build', 'test', 'style') { continue }
                if ($breaking) { $foundBump = 'breaking' } elseif ($type -eq 'feat' -and $foundBump -eq 'patch') { $foundBump = 'minor' }
            }
            else { $text = $subject }
            if (-not $groups.ContainsKey($type)) { $groups[$type] = [System.Collections.Generic.List[string]]::new() }
            $groups[$type].Add("- $text ($ref)")
        }
        $rendered = [System.Collections.Generic.List[string]]::new()
        foreach ($type in $titles.Keys) {
            if (-not $groups.ContainsKey($type)) { continue }
            $rendered.Add("## $($titles[$type])")
            $rendered.Add('')
            $rendered.AddRange([string[]]$groups[$type])
            $rendered.Add('')
        }
        return [pscustomobject]@{ Lines = $rendered; Bump = $foundBump; Length = ($rendered -join "`n").Length }
    }

    $result = Group-Entries @('log', '--no-merges', '--format=%h%x1f%s%x1f%b%x1e', "$previous..$Head") $false
    $bump = $result.Bump
    $sectionLines = $result.Lines
    if ($result.Length -gt $maxSectionChars) {
        # GitHub release bodies cap at 125,000 characters; fall back to first-parent PRs so Highlights still fit.
        $prResult = Group-Entries @('log', '--first-parent', '--format=%h%x1f%s%x1f%b%x1e', "$previous..$Head") $true
        $sectionLines = $prResult.Lines
        Write-Host "commit-level notes ($($result.Length) chars) exceed GitHub's release body budget; using first-parent PR summary ($($prResult.Length) chars)"
    }
    $lines.AddRange([string[]]$sectionLines)
    # A login when GitHub knows the commit's author; else the name, never the email.
    $sha = (git rev-parse $Head).Trim()
    $rows = gh api "repos/$repository/compare/$previous...$sha" --paginate --jq '.commits[] | [.author.login, .author.type, .commit.author.name] | @tsv'
    if ($LASTEXITCODE -ne 0) { throw 'gh api compare failed' }
    Add-Contributors @(Get-People $rows)
    $lines.Add("**Full changes:** https://github.com/$repository/compare/$previous...v$Version")
    Write-Host "commits since $previous suggest a $bump bump (0.x: breaking or feat raise the minor, fix the patch)"
}

$lines.Add('')
$lines.Add('Verify the download against the `.sha256` file, or with `gh attestation verify <zip> --repo LocalExile/LocalExile`. Not signed: Windows SmartScreen and antivirus may warn.')
Set-Content $Output $lines -Encoding utf8
