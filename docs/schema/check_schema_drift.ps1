<#
  타겟 DB 가 베이스라인(naims2_schema.json)에서 얼마나 벗어났는지 점검한다.

  왜 있나:
    261103 종합묶음 1~7 로 NAIMS2 스키마가 세대 전환됐고, 환경마다 적용 상태가 다르다.
    "틀린 값" 보다 "틀린 줄 모르는 상태" 가 위험하므로, 이관 전에 차이를 눈에 보이게 한다.

  기본은 경고 후 통과다(종료코드 0).
    -Required 를 준 경우에만 차이가 있으면 실패(종료코드 2)로 끝낸다.
    이 스위치는 공식·납품 이관에서만 쓴다. 개발 부트스트랩과 공식 판정을 같은 조건에 섞지 않는다.

  이 스크립트는 빌드 경로에 들어가지 않는다 — 손으로, 또는 공식 이관 절차에서만 돌린다.

  DEFAULT 는 보고만 한다(2026-11-04 추가, docs/13 M2).
    2026-11-03 enum DEFAULT 0 규칙(S1)으로 DEFAULT 가 환경마다 달라졌다. 그러나 마이그레이터는
    enum 값을 늘 명시해서 쓰므로 DEFAULT 차이는 이관 동작을 바꾸지 않는다 — 바뀌는 것은 "0 을
    어떻게 읽나" 뿐이다. 그래서 DEFAULT 차이는 -Required 판정(종료코드)에 넣지 않는다.
    이관을 막을 이유가 없는 것으로 공식 이관을 막지 않는다.

  예)
    .\check_schema_drift.ps1 -Database NAIMS2_OfflineSim -Server localhost
    .\check_schema_drift.ps1 -Required                      # 공식 이관 전 판정
    .\check_schema_drift.ps1 -Baseline .\naims2_schema.json -Database NAIMS2_DBMig_Test -Server localhost
#>
[CmdletBinding()]
param(
  [string]$Server   = '192.168.200.205',
  [string]$Database = 'NAIMS2',
  [string]$Baseline,
  [switch]$SqlAuth,
  [string]$User     = 'NAIMS2DB',
  [switch]$Required
)

$ErrorActionPreference = 'Stop'

if (-not $Baseline) {
  # 12-15 개발 서버 덤프(naims2_schema_1215.json)가 있으면 그것을 기본 기준본으로 쓴다. 12-07 기준본은 11-30 시점이라
  # 폐기 표 4개·신규 열이 항상 차이로 걸린다. 옛 기준본은 -Baseline 으로 지정한다.
  $Baseline = Join-Path $PSScriptRoot 'naims2_schema_1215.json'
  if (-not (Test-Path $Baseline)) { $Baseline = Join-Path $PSScriptRoot 'naims2_schema.json' }
}

if (-not (Test-Path $Baseline)) {
  Write-Warning "베이스라인이 없습니다: $Baseline"
  Write-Warning "  dump_naims2.ps1 -Json 으로 먼저 만드세요. 점검을 건너뜁니다."
  exit 0      # 없으면 경고 후 통과 — 기본값은 막지 않는다.
}

# ── 베이스라인 ────────────────────────────────────────────────────────
# -Encoding UTF8: Windows PowerShell 5.1 은 BOM 없는 UTF-8 을 ANSI(CP949)로 읽는다 — 베이스라인 default 에 한글이 있다.
$base = Get-Content -Raw -Encoding UTF8 -Path $Baseline | ConvertFrom-Json
$baseMap = @{}
foreach ($c in $base.columns) { $baseMap["$($c.table).$($c.column)"] = $c }

# ── 현재 DB ──────────────────────────────────────────────────────────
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
  Write-Warning "DB 접속 실패($Server / $Database): $($_.Exception.Message)"
  if ($Required) { Write-Error "공식 이관 판정인데 타겟 DB 에 붙지 못했습니다." -ErrorAction Continue; exit 2 }
  Write-Warning "  점검을 건너뜁니다(기본은 통과)."
  exit 0
}

$cmd = $cn.CreateCommand()
$cmd.CommandText = @'
SELECT t.name AS tbl, c.name AS col, ty.name AS typ,
       c.max_length AS ml, c.precision AS pr, c.scale AS sc,
       c.is_nullable AS nb, c.is_identity AS idt, c.is_computed AS cmp,
       dc.definition AS dflt
FROM sys.tables t
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
ORDER BY t.name, c.column_id
'@
$cmd.CommandTimeout = 120     # 기본 30초는 큰 카탈로그에서 모자란다(F: 포화 때 두 번 실패했다).
try { $r = $cmd.ExecuteReader() } catch {
  # 질의 실패 = 점검을 못 한 것. 기본은 경고 후 통과, 공식 이관(-Required)에서만 막는다.
  Write-Warning "카탈로그 조회 실패($Server / $Database): $($_.Exception.Message)"
  $cn.Close()
  if ($Required) { Write-Error "공식 이관 판정인데 스키마를 조회하지 못했습니다." -ErrorAction Continue; exit 2 }
  Write-Warning "  점검을 건너뜁니다(기본은 통과)."
  exit 0
}
$nowMap = @{}
while ($r.Read()) {
  $typ = [string]$r["typ"]; $ml = [int]$r["ml"]; $pr = [int]$r["pr"]; $sc = [int]$r["sc"]
  $t2 = $typ
  if ($typ -match '^(varchar|char|binary|varbinary)$') {
    if ($ml -eq -1) { $t2 = "$typ(max)" } else { $t2 = "$typ($ml)" }
  } elseif ($typ -match '^(nvarchar|nchar)$') {
    if ($ml -eq -1) { $t2 = "$typ(max)" } else { $t2 = "$typ($($ml/2))" }
  } elseif ($typ -match '^(decimal|numeric)$') { $t2 = "$typ($pr,$sc)" }
  $k = "$([string]$r['tbl']).$([string]$r['col'])"
  $dflt = if ($r["dflt"] -is [DBNull]) { $null } else { [string]$r["dflt"] }
  $nowMap[$k] = [pscustomobject]@{
    table = [string]$r["tbl"]; column = [string]$r["col"]; type = $t2
    nullable = [bool]$r["nb"]; identity = [bool]$r["idt"]; computed = [bool]$r["cmp"]
    default = $dflt
  }
}
$r.Close()

# S1 확정 흔적: U_20_DefaultZero.sql 이 확정(@Commit=1)되면 이 백업표가 남는다.
$cmdM = $cn.CreateCommand()
$cmdM.CommandTimeout = 120
$cmdM.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = N'MIG_DEFZERO_BACKUP'"
$hasDefZeroBackup = ([int]$cmdM.ExecuteScalar()) -gt 0
$cn.Close()

# ── 대조 ─────────────────────────────────────────────────────────────
$added   = New-Object System.Collections.Generic.List[string]
$removed = New-Object System.Collections.Generic.List[string]
$changed = New-Object System.Collections.Generic.List[string]

foreach ($k in $nowMap.Keys) { if (-not $baseMap.ContainsKey($k)) { $added.Add($k) } }
foreach ($k in $baseMap.Keys) { if (-not $nowMap.ContainsKey($k)) { $removed.Add($k) } }
foreach ($k in $nowMap.Keys) {
  if (-not $baseMap.ContainsKey($k)) { continue }
  $a = $baseMap[$k]; $b = $nowMap[$k]
  if ($a.type -ne $b.type) { $changed.Add("$k : $($a.type) -> $($b.type)") }
  elseif ([bool]$a.nullable -ne [bool]$b.nullable) {
    $an = if ([bool]$a.nullable) { 'NULL' } else { 'NOT NULL' }
    $bn = if ([bool]$b.nullable) { 'NULL' } else { 'NOT NULL' }
    $changed.Add("$k : $an -> $bn")
  }
}

# ── 묶음 프로브 (세대 판정) ───────────────────────────────────────────
#   11번 설계서 5절의 프로브와 같은 열을 본다. 묶음 번호로 되짚을 수 있게 둔다.
$probes = @(
  @{ id='distanceM'; key='STD_NB_SNIPPET.DISTANCE_M';    bundle='2·3 거리단위' }
  @{ id='sonarKind'; key='STD_ACTV_SONAR.SONAR_KIND';    bundle='1 STD소나' }
  @{ id='enumFinal'; key='PREC_SRC_SIG.OPERATION_STATE'; bundle='5 통합상태값' }
  @{ id='prereq';    key='RAW_COLLECT_SIG.ASSIGN_PRECISE'; bundle='7 선행이관' }
)

Write-Host ""
Write-Host "== 묶음 프로브 ($Server / $Database) =="
$present = 0
foreach ($p in $probes) {
  $has = $nowMap.ContainsKey($p.key)
  if ($has) { $present++ }
  $hasLabel = if ($has) { '있음' } else { '없음' }
  Write-Host ("  {0,-10} {1,-38} {2}  [묶음 {3}]" -f $p.id, $p.key, $hasLabel, $p.bundle)
}
$gen = if ($present -eq $probes.Count) { 'Final1 (신세대)' }
       elseif ($present -eq 0)         { 'Legacy0 (구세대)' }
       else                            { "혼재 — 프로브 $present/$($probes.Count)" }
Write-Host ("  => 세대: {0}" -f $gen)

Write-Host ""
Write-Host "== 베이스라인 대조 =="
Write-Host ("  베이스라인 {0} ({1} / {2}, 열 {3}개)" -f $Baseline, $base.server, $base.database, $base.columns.Count)
Write-Host ("  현재       열 {0}개" -f $nowMap.Count)
Write-Host ("  추가 {0} · 삭제 {1} · 변경 {2}" -f $added.Count, $removed.Count, $changed.Count)

foreach ($x in ($added   | Sort-Object)) { Write-Host "    + $x" }
foreach ($x in ($removed | Sort-Object)) { Write-Host "    - $x" }
foreach ($x in ($changed | Sort-Object)) { Write-Host "    ~ $x" }

# ── DEFAULT 대조 (보고 전용 — 종료코드에 넣지 않는다) ─────────────────
Write-Host ""
Write-Host "== DEFAULT 대조 (보고 전용) =="
$baseHasDefault = ($base.columns.Count -gt 0) -and ($null -ne ($base.columns[0].PSObject.Properties['default']))
$defChanged = New-Object System.Collections.Generic.List[string]
if (-not $baseHasDefault) {
  Write-Host "  베이스라인에 default 가 없습니다 — dump_naims2.ps1 -Json 으로 다시 뜨면 비교합니다."
} else {
  foreach ($k in $nowMap.Keys) {
    if (-not $baseMap.ContainsKey($k)) { continue }
    $a = [string]$baseMap[$k].default; $b = [string]$nowMap[$k].default
    if ($a -ne $b) {
      $al = if ($a) { $a } else { '(없음)' }; $bl = if ($b) { $b } else { '(없음)' }
      $defChanged.Add("$k : DEFAULT $al -> $bl")
    }
  }
  Write-Host ("  DEFAULT 변경 {0}" -f $defChanged.Count)
  foreach ($x in ($defChanged | Sort-Object)) { Write-Host "    ~ $x" }
}

# ── S1 enum DEFAULT 0 규칙 적용 상태 (보고 전용) ─────────────────────
#   기준 열 이름은 mapping_rules.json 의 zeroRowAudit.columns (NAIMS2 D_Check_ZeroRows.sql 에서 옮긴 것).
#   "DEFAULT 가 있는데 0 이 아닌 enum 열" 이 0 개면 S1 이 적용된 상태다(D_Check 의 위반 열 점검과 같다).
Write-Host ""
Write-Host "== S1 enum DEFAULT 0 규칙 (보고 전용) =="
$rulesPath = Join-Path $PSScriptRoot '..\..\RawCollectMigrator\Features\DbToDb\mapping_rules.json'
if (-not (Test-Path $rulesPath)) {
  Write-Host "  mapping_rules.json 을 찾지 못해 건너뜁니다: $rulesPath"
} else {
  $enumNames = @{}
  foreach ($n in (Get-Content -Raw -Encoding UTF8 -Path $rulesPath | ConvertFrom-Json).zeroRowAudit.columns) { $enumNames[[string]$n] = $true }
  $viol = New-Object System.Collections.Generic.List[string]
  foreach ($c in $nowMap.Values) {
    if (-not $enumNames.ContainsKey($c.column)) { continue }
    if ($c.type -notin @('int','smallint','tinyint')) { continue }
    if ($c.table -like 'MIG_*' -or $c.table -like 'ZZ_*') { continue }
    if ($c.default -and $c.default -notin @('((0))','(0)')) { $viol.Add("$($c.table).$($c.column) DEFAULT $($c.default)") }
  }
  $bkLabel = if ($hasDefZeroBackup) { '있음' } else { '없음' }
  Write-Host ("  0 이 아닌 DEFAULT 를 가진 enum 열 {0}개 · U_20 백업표(MIG_DEFZERO_BACKUP) {1}" -f $viol.Count, $bkLabel)
  foreach ($x in ($viol | Sort-Object)) { Write-Host "    ! $x" }
  #   S1 은 신세대(1-based) 규약이다. 구세대에서 0 은 정상값(DELETED=0 = 삭제 아님)이므로
  #   "위반 0개" 가 나와도 그것은 우연이다 — 구세대에 "결함 표식" 해석을 붙이면 거꾸로 읽힌다.
  $s1 = if ($present -ne $probes.Count)              { '해당 없음 — 신세대가 아니다. 이 DB 에서 enum 0 은 0-based 정상값이다' }
        elseif ($viol.Count -eq 0 -and $hasDefZeroBackup) { '적용 — 이 DB 에서 enum 0 은 "결함 표식" 이다' }
        elseif ($viol.Count -eq 0)                   { '규칙과 일치(백업표 없음 — U_20 없이 처음부터 0 이었거나 수동 적용)' }
        else                                         { '미적용 — 신세대지만 enum 0 은 아직 "기본값" 일 수 있다' }
  Write-Host ("  => S1: {0}" -f $s1)
  Write-Host  "     이관 동작은 같다(마이그레이터는 enum 값을 명시해 쓴다). check_zero_rows.ps1 결과를 읽는 기준만 달라진다."
}

$total = $added.Count + $removed.Count + $changed.Count

if ($total -eq 0) {
  Write-Host ""
  Write-Host "차이 없음."
  exit 0
}

Write-Host ""
if ($Required) {
  Write-Error "스키마가 베이스라인과 다릅니다($total 건). 공식 이관을 중단합니다." -ErrorAction Continue
  exit 2
}

Write-Warning "스키마가 베이스라인과 다릅니다($total 건). 기본값이라 통과시킵니다 — 공식 이관에서는 -Required 로 막힙니다."
exit 0
