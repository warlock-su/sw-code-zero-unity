$proj = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$versionPath = Join-Path $proj 'ProjectSettings/ProjectVersion.txt'
$version = (Select-String -LiteralPath $versionPath -Pattern '^m_EditorVersion: (\S+)$').Matches.Groups[1].Value
$exe = Join-Path $env:ProgramFiles "Unity/Hub/Editor/$version/Editor/Unity.exe"
$log = Join-Path $proj 'Logs/Editor-reopen3.log'
$argLine = '-projectPath "' + $proj + '" -acceptSoftwareTermsForThisRunOnly -logFile "' + $log + '"'
$p = Start-Process -FilePath $exe -ArgumentList $argLine -WorkingDirectory $proj -PassThru
Write-Output ("pid=" + $p.Id + " args=" + $argLine)
