<#
  타겟 DB 가 베이스라인(naims2_schema.json)에서 얼마나 벗어났는지 점검한다.

  왜 있나:
    261103 종합묶음 1~7 로 NAIMS2 스키마가 세대 전환됐고, 환경마다 적용 상태가 다르다.
    "틀린 값" 보다 "틀린 줄 모르는 상태" 가 위험하므로, 이관 전에 차이를 눈에 보이게 한다.

  기본은 경고 후 통과다(종료코드 0).
    -Required 를 준 경우에만 차이가 있으면 실패(종료코드 2)로 끝낸다.
    이 스위치는 공식·납품 이관에서만 쓴다. 개발 부트스트랩과 공식 판정을 같은 조건에 섞지 않는다.

  이 스크립트는 빌드 경로에 들어가지 않는다 — 손으로, 또는 공식 이관 절차에서만 돌린다.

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

if (-not $Baseline) { $Baseline = Join-Path $PSScriptRoot 'naims2_schema.json' }

if (-not (Test-Path $Baseline)) {
  Write-Warning "베이스라인이 없습니다: $Baseline"
  Write-Warning "  dump_naims2.ps1 -Json 으로 먼저 만드세요. 점검을 건너뜁니다."
  exit 0      # 없으면 경고 후 통과 — 기본값은 막지 않는다.
}

# ── 베이스라인 ────────────────────────────────────────────────────────
$base = Get-Content -Raw -Path $Baseline | ConvertFrom-Json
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
  if ($Required) { Write-Error "공식 이관 판정인데 타겟 DB 에 붙지 못했습니다."; exit 2 }
  Write-Warning "  점검을 건너뜁니다(기본은 통과)."
  exit 0
}

$cmd = $cn.CreateCommand()
$cmd.CommandText = @'
SELECT t.name AS tbl, c.name AS col, ty.name AS typ,
       c.max_length AS ml, c.precision AS pr, c.scale AS sc,
       c.is_nullable AS nb, c.is_identity AS idt, c.is_computed AS cmp
FROM sys.tables t
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
ORDER BY t.name, c.column_id
'@
$r = $cmd.ExecuteReader()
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
  $nowMap[$k] = [pscustomobject]@{
    table = [string]$r["tbl"]; column = [string]$r["col"]; type = $t2
    nullable = [bool]$r["nb"]; identity = [bool]$r["idt"]; computed = [bool]$r["cmp"]
  }
}
$r.Close(); $cn.Close()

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

$total = $added.Count + $removed.Count + $changed.Count

if ($total -eq 0) {
  Write-Host ""
  Write-Host "차이 없음."
  exit 0
}

Write-Host ""
if ($Required) {
  Write-Error "스키마가 베이스라인과 다릅니다($total 건). 공식 이관을 중단합니다."
  exit 2
}

Write-Warning "스키마가 베이스라인과 다릅니다($total 건). 기본값이라 통과시킵니다 — 공식 이관에서는 -Required 로 막힙니다."
exit 0
