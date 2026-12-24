#Requires -Version 5.1
# Checks the language tables of the app (AppStrings.cs) and of the Core (CoreStrings.cs), and every key they reference.
# Usage: .\scripts\check-localization.ps1
# Exit code 0 when every check passes, 1 otherwise. Runs in Windows PowerShell 5.1 and PowerShell 7.

$ErrorActionPreference = 'Stop'

$sourceDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$referenceTable = 'Zh'
$translatedTables = @('En', 'PtBr')
# A language is listed by its own name, so this value keeps Chinese text in every table.
$nativeNameKeys = @('Settings.LanguageSimplifiedChinese')

$tablePattern = 'IReadOnlyDictionary<string, string>\s+(\w+)\s*=\s*new Dictionary<string, string>\s*\{(.*?)\n\s*\};'
$entryPattern = '(?m)^\s*\["([^"]+)"\]\s*=\s*"((?:[^"\\]|\\.)*)"\s*,?\s*$'
$formatIndexPattern = '\{\{|\{(\d+)(?=[,:}])'
$cjkPattern = '[\u4e00-\u9fff]'
$projects = @(
    @{ Dir = 'WSLCC.App'; Tables = 'AppStrings.cs'; CodeKeyPattern = '\bL\.Get(?:Format)?\s*\(\s*"([^"]+)"' }
    @{ Dir = 'WSLCC.Core'; Tables = 'CoreStrings.cs'; CodeKeyPattern = '\bCoreText\.Get\s*\(\s*"([^"]+)"' }
)
$xamlKeyPattern = '\{\w+:Tr\s+Key\s*=\s*([^\s,}]+)\s*\}'
$xamlCommentPattern = '(?s)<!--.*?-->'
# A key can also reach L.Get through a variable or a ?: operator. Every literal with the shape of a key counts, when its
# first part is one that the tables use.
$literalKeyPattern = '"([A-Z][A-Za-z]+(?:\.[A-Za-z0-9]+)+)"'
$plainCallPattern = '\b(?:L\.Get(?:Format)?|CoreText\.Get)\s*\(\s*"([^"]+)"\s*\)'
$argumentPattern = '(?:[^,()]|\([^()]*\))*'
$formatCallPattern = "\b(?:L\.GetFormat|CoreText\.Get)\s*\(\s*($argumentPattern),"
$typeArgumentsPattern = '<(?:[^<>]|<[^<>]*>)*>'
# Chinese text in the Core is allowed where the output of wslc is compared, and in the issue report, which goes to the upstream project.
$coreTextPattern = '"[^"]*[\u4e00-\u9fff][^"]*"'
$coreAllowedPattern = '^\s*(//|\*|/\*)'
# An English sentence in the Core belongs in the tables too, except in the errors that only a programmer can cause
# and in the comments of a new settings.yaml. It is found by a capital word with two lower-case words after it.
$coreSentencePattern = '"[^"]*\b[A-Z][a-z]+( [a-z]+){2,}'
$coreSentenceAllowedPattern = '^\s*(//|\*|/\*)|InvalidOperationException\(|nameof\(|"# '
# PowerShell fills the placeholder of this one in, inside the elevated script of this file.
$filledLaterKeys = @{ 'Provision.MsiNotSigned' = 'WslcProvisioningService.cs' }
$coreAllowedFiles = @('IssueReportBuilder.cs', 'WslcErrorText.cs')

$problems = [System.Collections.Generic.List[string]]::new()

function Get-FormatIndices([string]$value) {
    $indices = foreach ($match in [regex]::Matches($value, $formatIndexPattern)) {
        if ($match.Groups[1].Success) { [int]$match.Groups[1].Value }
    }
    return (@($indices) | Sort-Object -Unique) -join ','
}

# The literals in the first argument of a call. When it is a variable: the ones that the file puts in it, with an
# assignment or, for a parameter, in the calls of its method.
function Get-KeyLiterals([string]$content, [string]$argument) {
    $texts = @($argument)
    if ($argument -match '^\w+$') {
        $texts = @([regex]::Matches($content, "\b$argument\s*=(?![=>])[^;]*") | ForEach-Object { $_.Value })
        foreach ($method in [regex]::Matches($content, "\b(\w+)\s*\(([^()]*)\bstring\s+$argument\b")) {
            $position = ($method.Groups[2].Value -replace $typeArgumentsPattern).Split(',').Count - 1
            $callPattern = "\b$($method.Groups[1].Value)\s*\((?:$argumentPattern,){$position}($argumentPattern)"
            $texts += [regex]::Matches($content, $callPattern) | ForEach-Object { $_.Groups[1].Value }
        }
    }
    foreach ($text in $texts) { [regex]::Matches($text, '"([^"]+)"') | ForEach-Object { $_.Groups[1].Value } }
}

$keyCount = 0
$referenceCount = 0
foreach ($project in $projects) {
    $projectDir = Join-Path $sourceDir $project.Dir
    $tablesFile = Join-Path $projectDir $project.Tables
    $source = [IO.File]::ReadAllText($tablesFile, [Text.Encoding]::UTF8)
    $tables = @{}
    foreach ($table in [regex]::Matches($source, $tablePattern, 'Singleline')) {
        $name = $table.Groups[1].Value
        $entries = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
        foreach ($entry in [regex]::Matches($table.Groups[2].Value, $entryPattern)) {
            $key = $entry.Groups[1].Value
            if ($entries.ContainsKey($key)) { $problems.Add("${name}: duplicate key '$key' (the later entry silently wins)") }
            $entries[$key] = $entry.Groups[2].Value
        }
        $tables[$name] = $entries
    }

    foreach ($name in @($referenceTable) + $translatedTables) {
        if (-not $tables.ContainsKey($name) -or $tables[$name].Count -eq 0) {
            Write-Host "check-localization: table '$name' not found or empty in $tablesFile" -ForegroundColor Red
            exit 1
        }
    }

    $reference = $tables[$referenceTable]
    foreach ($name in $translatedTables) {
        $table = $tables[$name]
        foreach ($key in $reference.Keys) {
            if (-not $table.ContainsKey($key)) { $problems.Add("${name}: missing key '$key'"); continue }
            $value = $table[$key]
            if ([string]::IsNullOrWhiteSpace($value)) { $problems.Add("${name}: empty value for '$key'") }
            if ((Get-FormatIndices $value) -ne (Get-FormatIndices $reference[$key])) {
                $problems.Add("${name}: format placeholders of '$key' differ from $referenceTable")
            }
            if ($value -match $cjkPattern -and $key -notin $nativeNameKeys) { $problems.Add("${name}: value of '$key' still has Chinese text") }
        }
        foreach ($key in $table.Keys) {
            if (-not $reference.ContainsKey($key)) { $problems.Add("${name}: key '$key' does not exist in $referenceTable") }
        }
    }

    $groups = [System.Collections.Generic.HashSet[string]]::new([string[]]@($reference.Keys | ForEach-Object { $_.Split('.')[0] }))
    $sourceFiles = Get-ChildItem $projectDir -Recurse -File -Include '*.cs', '*.xaml' |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.FullName -ne $tablesFile }
    foreach ($file in $sourceFiles) {
        $content = [IO.File]::ReadAllText($file.FullName, [Text.Encoding]::UTF8)
        $relative = $file.FullName.Substring($projectDir.Length + 1)
        $isXaml = $file.Extension -eq '.xaml'
        $keyPattern = if ($isXaml) { $xamlKeyPattern } else { $project.CodeKeyPattern }
        foreach ($match in [regex]::Matches($content, $keyPattern)) {
            $referenceCount++
            $key = $match.Groups[1].Value
            if (-not $reference.ContainsKey($key)) { $problems.Add("${relative}: references missing key '$key'") }
            elseif ($isXaml -and (Get-FormatIndices $reference[$key])) { $problems.Add("${relative}: markup shows the placeholder of '$key'") }
        }
        if (-not $isXaml) {
            foreach ($match in [regex]::Matches($content, $literalKeyPattern)) {
                $key = $match.Groups[1].Value
                if ($groups.Contains($key.Split('.')[0]) -and -not $reference.ContainsKey($key)) { $problems.Add("${relative}: '$key' looks like a key and is in no table") }
            }
            foreach ($match in [regex]::Matches($content, $plainCallPattern)) {
                $key = $match.Groups[1].Value
                if ($filledLaterKeys[$key] -ne $file.Name -and $reference.ContainsKey($key) -and (Get-FormatIndices $reference[$key])) { $problems.Add("${relative}: '$key' has a placeholder and gets no value") }
            }
            foreach ($match in [regex]::Matches($content, $formatCallPattern)) {
                $argument = $match.Groups[1].Value.Trim()
                $keys = @(Get-KeyLiterals $content $argument)
                if ($keys.Count -eq 0) { $problems.Add("${relative}: no key found in the file for '$argument'") }
                foreach ($key in $keys) {
                    if ($reference.ContainsKey($key) -and -not (Get-FormatIndices $reference[$key])) { $problems.Add("${relative}: '$key' gets a value and has no placeholder") }
                }
            }
        }
        if ($project.Dir -eq 'WSLCC.Core' -and $file.Name -notin $coreAllowedFiles) {
            $lineNumber = 0
            foreach ($line in $content -split "`n") {
                $lineNumber++
                if (($line -match $coreTextPattern -and $line -notmatch $coreAllowedPattern) -or
                    ($line -cmatch $coreSentencePattern -and $line -notmatch $coreSentenceAllowedPattern)) {
                    $problems.Add("${relative}:${lineNumber}: untranslated text: $($line.Trim())")
                }
            }
        }
        if ($isXaml) {
            # A comment keeps its line breaks, so the reported line number matches the file.
            $keepLineBreaks = [System.Text.RegularExpressions.MatchEvaluator] { param($comment) "`n" * ($comment.Value.Split("`n").Count - 1) }
            $markup = [regex]::Replace($content, $xamlCommentPattern, $keepLineBreaks)
            $lineNumber = 0
            foreach ($line in $markup -split "`n") {
                $lineNumber++
                if ($line -match $cjkPattern) { $problems.Add("${relative}:${lineNumber}: untranslated text in markup: $($line.Trim())") }
            }
        }
    }
    $keyCount += $reference.Count
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    Write-Host "check-localization: $($problems.Count) problem(s)" -ForegroundColor Red
    exit 1
}

Write-Host "check-localization: $keyCount keys in each of $(1 + $translatedTables.Count) tables, $referenceCount references, no untranslated markup"
exit 0
