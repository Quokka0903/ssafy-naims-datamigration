<#
  이관 대상 표의 enum 열에서 0 값 행(결함 표식)을 센다 — 읽기 전용. (2026-11-04, docs/13 M2)

  왜 있나:
    2026-11-03 enum DEFAULT 0 규칙(S1) 이후 enum 열의 0 은 "코드가 값을 안 넣었다" 는 결함 표식이다.
    그런데 이 열들에는 CHECK 가 거의 없어(12번 G2) 0 을 넣어도 INSERT 가 성공한다. DB 는 막지 않고,
    단위시험은 "규칙" 을 볼 뿐 "적재된 결과" 는 보지 못한다. 이 스크립트가 적재된 결과를 본다.

  판정은 "증분" 으로만 한다:
    개발 DB 에는 이미 0 값 행이 있고(2026-11-04 실측 수천 행), NAIMS2 결재(Q2=a)로 그대로 둔다.
    그래서 절대 수치로는 합격·불합격을 가르지 않는다. 이관 전 스냅숏(-Out)을 떠 두고,
    이관 후 -Compare 로 비교해 "우리가 늘린 0" 만 본다. 증분 0 이 합격선이다.

  점검 범위 (mapping_rules.json, 이 저장소 안):
    표 = zeroRowAudit.handWrittenTables ∪ plan[].target
    열 = 세대에 따라 다르다(schemaGeneration.probes 로 실측):
      신세대(Final1) — zeroRowAudit.columns 중 정수형(int·smallint·tinyint). NAIMS2 D_Check_ZeroRows.sql 과 같은 규칙.
      구세대(Legacy0) — enumDomains 의 표·열만(탐지종류 E22/E23). 구세대에서 enum 0 은 0-based 정상값이라
        (DELETED=0 = 삭제 아님) 세면 우리 정상 적재가 "결함 증분" 으로 잡힌다. 세대와 무관하게 0 이 규격 밖인
        열만 본다. 현장·폐쇄망이 구세대다.
      혼재 — 판정하지 않는다(경고 후 통과, -Required 면 실패).

  기본은 경고 후 통과다(종료코드 0). 접속 실패·규칙 파일 없음·스냅숏 불일치도 경고 후 통과.
    -Required 를 준 경우에만 증분이 있거나 비교할 수 없으면 실패(종료코드 2).
    이 스위치는 공식·납품 이관에서만 쓴다. 이 스크립트는 빌드 경로에 들어가지 않는다.

  예)
    .\check_zero_rows.ps1 -Out ..\..\tmp\zero_before.json                         # 이관 전
    .\check_zero_rows.ps1 -Compare ..\..\tmp\zero_before.json -Out ..\..\tmp\zero_after.json   # 이관 후
    .\check_zero_rows.ps1 -Server localhost -Database NAIMS2_DBMig_Test -Compare before.json -Required
#>
[CmdletBinding()]
param(
  [string]$Server   = '192.168.200.205',
  [string]$Database = 'NAIMS2',
  [string]$Out,
  [string]$Compare,
  [switch]$SqlAuth,
  [string]$User     = 'NAIMS2DB',
  [switch]$Required
)

$ErrorActionPreference = 'Stop'

function Stop-Soft([string]$msg) {
  Write-Warning $msg
  if ($Required) { Write-Error "공식 이관 판정인데 점검을 끝내지 못했습니다." -ErrorAction Continue; exit 2 }
  Write-Warning "  점검을 건너뜁니다(기본은 통과)."
  exit 0
}

# ── 범위 (SSOT) ──────────────────────────────────────────────────────
$rulesPath = Join-Path $PSScriptRoot '..\..\RawCollectMigrator\Features\DbToDb\mapping_rules.json'
if (-not (Test-Path $rulesPath)) { Stop-Soft "mapping_rules.json 이 없습니다: $rulesPath" }
$rules = Get-Content -Raw -Encoding UTF8 -Path $rulesPath | ConvertFrom-Json
$enumNames = @($rules.zeroRowAudit.columns)
$domainKeys = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
foreach ($d in $rules.enumDomains) { [void]$domainKeys.Add("$($d.target).$($d.column)") }
$tables = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
foreach ($t in $rules.zeroRowAudit.handWrittenTables) { [void]$tables.Add([string]$t) }
foreach ($p in $rules.plan) { [void]$tables.Add([string]$p.target) }
if ($enumNames.Count -eq 0 -or $tables.Count -eq 0) { Stop-Soft "mapping_rules.json 의 zeroRowAudit 가 비어 있습니다." }

# ── 접속 ─────────────────────────────────────────────────────────────
if ($SqlAuth) {
  $pw = $env:NAIMS2_PW
  if (-not $pw) {
    $sec = Read-Host -Prompt "$Database 비밀번호($User)" -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try { $pw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
  }
  $cs = "Server=tcp:$Server,1433;Database=$Database;User Id=$User;Password=$pw;" +
        "Encrypt=true;TrustServerCertificate=true;Connect Timeout=20;"
} else {
  $cs = "Server=$Server;Database=$Database;Integrated Security=SSPI;" +
        "Encrypt=true;TrustServerCertificate=true;Connect Timeout=20;"
}
try {
  $cn = New-Object System.Data.SqlClient.SqlConnection $cs
  $cn.Open()
} catch {
  Stop-Soft "DB 접속 실패($Server / $Database): $($_.Exception.Message)"
}

# ── 세대 판정 (SSOT 의 프로브 — TargetProfile.ProbeAsync 와 같은 열) ──────
$present = 0; $probeCount = @($rules.schemaGeneration.probes).Count
foreach ($p in $rules.schemaGeneration.probes) {
  $pc = $cn.CreateCommand()
  $pc.CommandText = "SELECT COUNT(*) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE t.name = @t AND c.name = @c"
  [void]$pc.Parameters.AddWithValue('@t', [string]$p.table)
  [void]$pc.Parameters.AddWithValue('@c', [string]$p.column)
  if ([int]$pc.ExecuteScalar() -gt 0) { $present++ }
}
$generation = if ($probeCount -gt 0 -and $present -eq $probeCount) { 'Final1' }
              elseif ($present -eq 0) { 'Legacy0' }
              else { 'Mixed' }
if ($generation -eq 'Mixed') {
  $cn.Close()
  Stop-Soft "세대가 섞여 있습니다(프로브 $present/$probeCount) — 0 의 뜻을 정할 수 없어 판정하지 않습니다."
}

# ── 대상 열 (카탈로그에서 — 표·열 이름은 신뢰된 출처다) ──────────────
$cmd = $cn.CreateCommand()
$cmd.CommandText = @'
SELECT t.name AS tbl, c.name AS col, ty.name AS typ, dc.definition AS dflt
FROM sys.tables t
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
WHERE t.schema_id = SCHEMA_ID(N'dbo') AND ty.name IN (N'int', N'smallint', N'tinyint')
ORDER BY t.name, c.name
'@
$targets = New-Object System.Collections.Generic.List[object]
$r = $cmd.ExecuteReader()
while ($r.Read()) {
  $t = [string]$r['tbl']; $c = [string]$r['col']
  if (-not $tables.Contains($t)) { continue }
  if ($generation -eq 'Final1') { if ($enumNames -notcontains $c) { continue } }
  else                          { if (-not $domainKeys.Contains("$t.$c")) { continue } }
  $d = if ($r['dflt'] -is [DBNull]) { $null } else { [string]$r['dflt'] }
  $targets.Add([pscustomobject]@{ table = $t; column = $c; default = $d })
}
$r.Close()

# ── 집계 ─────────────────────────────────────────────────────────────
function Q([string]$n) { '[' + $n.Replace(']', ']]') + ']' }
$rows = New-Object System.Collections.Generic.List[object]
foreach ($x in $targets) {
  $q = $cn.CreateCommand()
  $q.CommandTimeout = 300
  $q.CommandText = "SELECT ISNULL(SUM(CASE WHEN $(Q $x.column) = 0 THEN 1 ELSE 0 END), 0), COUNT_BIG(*) FROM dbo.$(Q $x.table)"
  $rr = $q.ExecuteReader(); [void]$rr.Read()
  $rows.Add([pscustomobject]@{
    table = $x.table; column = $x.column; zero = [long]$rr[0]; total = [long]$rr[1]; default = $x.default
  })
  $rr.Close()
}
$cn.Close()

Write-Host ""
Write-Host "== enum 0 값 행 ($Server / $Database) =="
if ($generation -eq 'Final1') {
  Write-Host "  세대 Final1 — zeroRowAudit.columns 전부를 본다(이 DB 에서 enum 0 = 결함 표식)."
} else {
  Write-Host "  세대 Legacy0 — 세대와 무관하게 0 이 규격 밖인 enumDomains 열만 본다(그 밖의 enum 0 은 0-based 정상값)."
}
Write-Host ("  점검 표 {0}개(이 DB 에 enum 열이 있는 표 {1}개) · 열 {2}개" -f $tables.Count, (@($targets.table | Sort-Object -Unique)).Count, $rows.Count)
$withZero = @($rows | Where-Object { $_.zero -gt 0 } | Sort-Object -Property zero -Descending)
Write-Host ("  0 값 행이 있는 열 {0}개 · 0 값 행 합계 {1}" -f $withZero.Count, (($rows | Measure-Object -Property zero -Sum).Sum))
foreach ($x in $withZero) {
  Write-Host ("    {0,-34} {1,-20} {2,8} / {3,-8} DEFAULT {4}" -f $x.table, $x.column, $x.zero, $x.total, $(if ($x.default) { $x.default } else { '(없음)' }))
}
Write-Host "  (절대 수치는 판정에 쓰지 않는다 — 기존 결함 행이 섞여 있다. 판정은 -Compare 의 증분으로 한다.)"

# ── 스냅숏 저장 ──────────────────────────────────────────────────────
if ($Out) {
  $payload = [pscustomobject]@{
    server = $Server; database = $Database; generation = $generation
    takenAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK')
    rows = $rows
  }
  $json = $payload | ConvertTo-Json -Depth 4
  [System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($Out), $json, (New-Object System.Text.UTF8Encoding $false))
  Write-Host "  스냅숏 → $Out"
}

if (-not $Compare) { exit 0 }

# ── 증분 판정 ─────────────────────────────────────────────────────────
Write-Host ""
Write-Host "== 이관 전 대비 증분 =="
if (-not (Test-Path $Compare)) { Stop-Soft "비교할 스냅숏이 없습니다: $Compare" }
$prev = Get-Content -Raw -Encoding UTF8 -Path $Compare | ConvertFrom-Json
if ($prev.server -ne $Server -or $prev.database -ne $Database) {
  Stop-Soft "스냅숏은 $($prev.server) / $($prev.database) 것이다 — 다른 DB 와는 비교하지 않는다."
}
if ($prev.generation -ne $generation) {
  Stop-Soft "스냅숏 세대($($prev.generation))와 지금 세대($generation)가 다르다 — 그 사이 묶음이 적용됐다. 0 의 뜻이 달라 비교하지 않는다."
}
$before = @{}
foreach ($x in $prev.rows) { $before["$($x.table).$($x.column)"] = $x }

$grew = New-Object System.Collections.Generic.List[string]
$newRowsByTable = @{}
foreach ($x in $rows) {
  $k = "$($x.table).$($x.column)"
  $z0 = 0; $n0 = 0
  if ($before.ContainsKey($k)) { $z0 = [long]$before[$k].zero; $n0 = [long]$before[$k].total }
  $dz = $x.zero - $z0
  $newRowsByTable[$x.table] = [Math]::Max([long]$newRowsByTable[$x.table], $x.total - $n0)
  if ($dz -gt 0) { $grew.Add(("{0} : 0 값 행 +{1} ({2} → {3}, 이 표 행 증분 {4})" -f $k, $dz, $z0, $x.zero, ($x.total - $n0))) }
}
$added = ($newRowsByTable.Values | Measure-Object -Sum).Sum
Write-Host ("  스냅숏 {0} ({1}) · 표별 행 증분 합계 {2}" -f $Compare, $prev.takenAt, $added)
if ($added -eq 0) {
  Write-Warning "  행이 하나도 늘지 않았습니다 — 이관 전·후가 아니라 같은 시점끼리 비교했을 수 있습니다."
}

if ($grew.Count -eq 0) {
  Write-Host "  0 값 행 증분 없음 — 합격."
  exit 0
}
foreach ($x in $grew) { Write-Host "    + $x" }
Write-Host ""
if ($Required) {
  Write-Error "이관이 enum 열에 0 값 행을 늘렸습니다($($grew.Count) 열). 공식 이관 판정 실패." -ErrorAction Continue
  exit 2
}
Write-Warning "이관이 enum 열에 0 값 행을 늘렸습니다($($grew.Count) 열). 기본값이라 통과시킵니다 — 공식 이관에서는 -Required 로 막힙니다."
exit 0
