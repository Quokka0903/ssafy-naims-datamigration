<#
  이관된 시간값이 실제로 맞게 들어갔는지 "값" 으로 본다 — 읽기 전용. (2026-11-30, docs/15 T1~T4 의 사후 그물)

  왜 있나:
    단위시험은 "규칙" 을 보고, check_schema_drift.ps1 은 "열 모양" 을 본다. 적재된 시간값 자체를 보는
    수단이 없었다. 2026-11-30 에 고친 결함 넷(docs/15)은 전부 INSERT 가 성공한 채 조용히 틀리는 종류라
    DB 도 막아 주지 않는다. 이 스크립트가 적재된 결과를 본다.

  점검 4가지:
    (A) 1/300초 격자 — datetime2(7) 열의 소수부가 1/300초 눈금에만 떨어지면 AddWithValue(DateTime) 로
        깎인 값이다(docs/15 T1). 지문: (DATEPART(NANOSECOND, 열) / 100) % 100000 ∈ {0, 33333, 66667}.
        한 행은 우연히 걸릴 수 있으므로 **비율로** 판정한다. 그리고 0 은 판별력이 없다 —
        정수 초·0.01초 배수(ms 정밀도 원값에 흔하다)도 0 이 된다. 그래서 0 이 아닌 행(판별 표본)만 분모로 쓰고
        그중 {33333, 66667} 비율을 본다. 거의 전부면 깎임, 거의 없으면 정상, 사이면 섞임.
        대상: mapping_rules.json 의 우리가 쓰는 표(plan[].target ∪ zeroRowAudit.handWrittenTables) 안에서
              카탈로그가 datetime2(7) 이라고 말하는 열 전부. 열 이름을 여기 박지 않는다.
    (B) 그램 blob TS16 — R8 66B 헤더(태그 2 + StartTS16 + EndTS16 + FrameCount …)의 시작·끝 시각과
        첫·끝 프레임 TS16 을 SQL_TIMESTAMP_STRUCT 로 읽는다(docs/15 T3).
          ① 달력값으로 성립하나  ② fraction % 100 == 0  ③ 끝 프레임 == 헤더 끝 시각
          ④ TS16 오프셋 4(정본: 일, 옛 SYSTEMTIME: 요일)가 1~31 이고 0~6 에 쏠려 있지 않나
        규격 정본: RawCollectMigrator/Features/DbToDb/Models/GramTimestamp.cs ·
                   Models/GramHeader66.cs (← NAIMS2 260128_svn Common/Time/GramTimestampCodec.cs).
        그 코드를 불러 쓰지 않는다(빌드 산출물에 기대게 된다). 같은 규격을 여기서 따로 읽는다 —
        GramTimestampLayoutTests 와 같은 태도다: 우리 판독기로 우리 출력을 읽으면 둘이 같이 틀려도 통과한다.
        대상: 우리가 쓰는 표와 그 FK 자식표(산출 자식 STD_AI_SPECTROGRAM 등)의 varbinary 열 중
              이름에 GRAM 이 든 열(-AllBlobs 면 이 DB 의 모든 varbinary 열)에서
              앞 2바이트가 수동 계열 R8 태그인 값. 능동 계열(E0~E3)은 헤더가 달라 해당 없음.
              -MaxBlobRows N 이면 열마다 앞 N 행만 본다(기본 0 = 전부).
    (C) 스니펫 음원 구간 — A_START/END_DATETIME(NB) · A_START/END_DATETIME_KST(AI·TR, 이름 비대칭)이
        같은 행 SNIPPET_START_DATETIME 이상 · SNIPPET_END_DATETIME 이하인지, 시작 ≤ 끝인지(docs/15 T4).
        레거시 이관 행은 스니펫 시각과 **같아야** 한다(구간이 하나뿐) — 같은 행 수를 따로 낸다.
        스니펫 시각 열이 없는 표(AI·TR)는 시작 ≤ 끝과 DET_DATETIME 날짜 일치만 본다.
        열 이름 정본: Features/DbToDb/Services/SnippetAudioRegion.cs.
    (D) 유니크 인덱스 NULL — 우리가 쓰는 표의 유니크 인덱스(PK 제외, 필터 없음) 키 중 NULL 허용 열에
        NULL 이 있는지. SQL Server 는 NULL 을 같은 값으로 보므로 같은 부모의 두 번째 행부터 중복 키로 터진다.
        시각 열(mapping_rules.json ssTimeColumns)이면 불합격, 그 밖은 보고만 한다.
    머리에 ssTimeColumns 프로브(Absolute / DayOffsetMicros / Both)를 같이 보인다 — TargetProfile 과 같은 판정이다.

  기본은 경고 후 통과다(종료코드 0). 접속 실패·규칙 파일 없음·표 없음·열 없음도 경고 후 통과.
    표·열이 없거나 꼴이 다르면(구세대 DayOffsetMicros 타겟 등) 그 항목은 "해당 없음" 으로 넘긴다.
    -Required 를 준 경우에만 불합격이 있거나 점검을 끝내지 못하면 실패(종료코드 2).
    이 스위치는 공식·납품 이관에서만 쓴다. 이 스크립트는 빌드 경로에 들어가지 않는다 — 손으로만 돌린다.

  판정은 둘 중 하나다:
    절대 — 지금 DB 에 있는 행 전부를 본다. 이관 전부터 있던 행(앞선 이관본·클라이언트 행)도 섞인다.
    증분 — -Compare <이관 전 -Out 스냅숏> 을 주면 늘어난 몫만으로 판정한다(check_zero_rows.ps1 과 같은 태도).
           이관 직후 판정은 이쪽으로 한다. (D) 는 증분과 무관하게 지금 NULL 이 있으면 불합격이다.

  실행 시간: blob 다수가 FILESTREAM 이라 (B) 가 대부분을 먹는다. 2026-11-30 NAIMS2_QA(R8 blob 287건) 약 16분.
    급하면 -MaxBlobRows N 으로 열마다 앞 N 행만 본다.

  -Server / -Database 는 반드시 준다(기본값 없음). 개발 DB 를 실수로 치지 않게 하려는 것이다.
  비밀번호는 -SqlAuth 일 때 환경변수 NAIMS2_PW 또는 프롬프트로만 받는다. 화면에는 Password=*** 로 가린다.

  예)
    .\check_time_values.ps1 -Server localhost -Database NAIMS2_QA
    .\check_time_values.ps1 -Server localhost -Database NAIMS2_QA -Out ..\..\tmp\time_before.json                  # 이관 전
    .\check_time_values.ps1 -Server localhost -Database NAIMS2_QA -Compare ..\..\tmp\time_before.json -Out ..\..\tmp\time_after.json   # 이관 후
    .\check_time_values.ps1 -Server localhost -Database NAIMS2_DBMig_Copy             # 구세대 — 대부분 해당 없음
    .\check_time_values.ps1 -Server localhost -Database NAIMS2_QA -Required            # 공식 이관 후 판정
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)][string]$Server,
  [Parameter(Mandatory = $true)][string]$Database,
  [string]$Out,
  [string]$Compare,
  [int]$MinSample   = 30,
  [int]$MaxBlobRows = 0,
  [switch]$AllBlobs,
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

function Q([string]$n) { '[' + $n.Replace(']', ']]') + ']' }

# ── 범위 (SSOT) ──────────────────────────────────────────────────────
$rulesPath = Join-Path $PSScriptRoot '..\..\RawCollectMigrator\Features\DbToDb\mapping_rules.json'
if (-not (Test-Path $rulesPath)) { Stop-Soft "mapping_rules.json 이 없습니다: $rulesPath" }
$rules = Get-Content -Raw -Encoding UTF8 -Path $rulesPath | ConvertFrom-Json
$tables = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
foreach ($t in $rules.zeroRowAudit.handWrittenTables) { [void]$tables.Add([string]$t) }
foreach ($p in $rules.plan) { [void]$tables.Add([string]$p.target) }
if ($tables.Count -eq 0) { Stop-Soft "mapping_rules.json 에서 점검할 표를 하나도 얻지 못했습니다(plan · zeroRowAudit.handWrittenTables)." }
$ssSpec = $rules.ssTimeColumns

# 비교 스냅숏은 오래 걸리는 점검 전에 먼저 확인한다.
$prev = $null
if ($Compare) {
  if (-not (Test-Path $Compare)) { Stop-Soft "비교할 스냅숏이 없습니다: $Compare" }
  $prev = Get-Content -Raw -Encoding UTF8 -Path $Compare | ConvertFrom-Json
  if ($prev.server -ne $Server -or $prev.database -ne $Database) {
    Stop-Soft "스냅숏은 $($prev.server) / $($prev.database) 것이다 — 다른 DB 와는 비교하지 않는다."
  }
}
$ssTimeNames = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
if ($ssSpec) {
  foreach ($n in @($ssSpec.absolute) + @($ssSpec.dayOffsetMicros)) { if ($n) { [void]$ssTimeNames.Add([string]$n) } }
}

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
$csShown = $cs -replace 'Password=[^;]*', 'Password=***'
Write-Host ""
Write-Host "접속: $csShown"
try {
  $cn = New-Object System.Data.SqlClient.SqlConnection $cs
  $cn.Open()
} catch {
  Stop-Soft "DB 접속 실패($Server / $Database): $($_.Exception.Message)"
}

function Invoke-Rows([string]$sql, [hashtable]$params) {
  $c = $cn.CreateCommand()
  $c.CommandTimeout = 600
  $c.CommandText = $sql
  if ($params) { foreach ($k in $params.Keys) { [void]$c.Parameters.AddWithValue($k, $params[$k]) } }
  $da = New-Object System.Data.SqlClient.SqlDataAdapter $c
  $dt = New-Object System.Data.DataTable
  [void]$da.Fill($dt)
  return ,$dt
}

# 카탈로그 한 번에 — 표·열 이름은 여기서 얻는다(신뢰된 출처).
$catalog = Invoke-Rows @'
SELECT t.name AS tbl, c.name AS col, ty.name AS typ, c.scale AS sc, c.is_nullable AS nb, c.max_length AS ml
FROM sys.tables t
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
WHERE t.schema_id = SCHEMA_ID(N'dbo')
ORDER BY t.name, c.column_id
'@ $null
$colsByTable = @{}
foreach ($row in $catalog.Rows) {
  $t = [string]$row.tbl
  if (-not $colsByTable.ContainsKey($t)) {
    $colsByTable[$t] = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
  }
  $colsByTable[$t][[string]$row.col] = $row
}
function Has-Col([string]$t, [string]$c) { $colsByTable.ContainsKey($t) -and $colsByTable[$t].ContainsKey($c) }

$verdicts = New-Object System.Collections.Generic.List[object]   # 불합격·경고 모음
function Add-Verdict([string]$check, [string]$what, [string]$level, [string]$msg) {
  $verdicts.Add([pscustomobject]@{ check = $check; target = $what; level = $level; message = $msg })
}

# ── 0. 발췌 시각 열 꼴 (TargetProfile.ProbeAsync 와 같은 판정) ─────────
Write-Host ""
Write-Host "== 0. 발췌 시각 열 꼴 ($Server / $Database) =="
$ssKinds = @()
if (-not $ssSpec -or -not $ssSpec.tables) {
  Write-Host "  mapping_rules.json 에 ssTimeColumns 가 없습니다 — 해당 없음."
} else {
  foreach ($t in $ssSpec.tables) {
    $t = [string]$t
    if (-not $colsByTable.ContainsKey($t)) { $kind = '표 없음 — 해당 없음' }
    else {
      $hasAbs = Has-Col $t ([string]$ssSpec.absolute[0])
      $hasUs  = Has-Col $t ([string]$ssSpec.dayOffsetMicros[0])
      $kind = if ($hasAbs -and $hasUs) { 'Both — 이관기는 중단한다(중간 상태)' }
              elseif ($hasAbs)        { "Absolute ($($ssSpec.absolute -join '/'))" }
              elseif ($hasUs)         { "DayOffsetMicros ($($ssSpec.dayOffsetMicros -join '/'))" }
              else                    { '두 꼴 다 없음 — 스키마 이상' }
      if ($hasAbs) {
        $ci = $colsByTable[$t][[string]$ssSpec.absolute[0]]
        $kind += " · $($ci.typ)($($ci.sc))"
      }
    }
    Write-Host ("  {0,-26} {1}" -f $t, $kind)
    $ssKinds += [pscustomobject]@{ table = $t; kind = $kind }
  }
}

# ── (A) 1/300초 격자 ─────────────────────────────────────────────────
Write-Host ""
Write-Host "== (A) 1/300초 격자 (datetime2(7) 열, 우리가 쓰는 표 $($tables.Count)개) =="
Write-Host "  판별 표본 = 소수부가 0.01초 배수가 아닌 행. 격자 = 그중 소수부 끝 5자리가 33333·66667 인 행."
$resA = New-Object System.Collections.Generic.List[object]
$skipA = New-Object System.Collections.Generic.List[string]
foreach ($t in ($tables | Sort-Object)) {
  if (-not $colsByTable.ContainsKey($t)) { $skipA.Add("$t (표 없음)"); continue }
  foreach ($ci in $colsByTable[$t].Values) {
    $typ = [string]$ci.typ
    if ($typ -notin @('datetime2', 'datetime', 'smalldatetime', 'datetimeoffset')) { continue }
    if ($typ -ne 'datetime2' -or [int]$ci.sc -ne 7) { $skipA.Add("$t.$($ci.col) ($typ($($ci.sc)) — 격자 판별 해당 없음)"); continue }
    $c = Q ([string]$ci.col)
    $f = "(DATEPART(NANOSECOND, $c) / 100) % 100000"
    $dt = Invoke-Rows @"
SELECT COUNT_BIG(*) AS total,
       ISNULL(SUM(CASE WHEN $c IS NULL THEN 1 ELSE 0 END), 0) AS nulls,
       ISNULL(SUM(CASE WHEN $c IS NOT NULL AND $f = 0 THEN 1 ELSE 0 END), 0) AS centi,
       ISNULL(SUM(CASE WHEN $f IN (33333, 66667) THEN 1 ELSE 0 END), 0) AS grid
FROM dbo.$(Q $t)
"@ $null
    $r = $dt.Rows[0]
    $total = [long]$r.total; $nulls = [long]$r.nulls; $centi = [long]$r.centi; $grid = [long]$r.grid
    $disc = $total - $nulls - $centi
    $ratio = if ($disc -gt 0) { [double]$grid / $disc } else { $null }
    $verdict = if ($total -eq 0) { '빈 표' }
               elseif ($disc -lt $MinSample) { "표본 부족(<$MinSample)" }
               elseif ($ratio -ge 0.99) { '불합격 — 깎임(1/300초)' }
               elseif ($ratio -le 0.01) { '정상' }
               else { '경고 — 섞임' }
    $resA.Add([pscustomobject]@{
      table = $t; column = [string]$ci.col; total = $total; nulls = $nulls; centi = $centi
      sample = $disc; grid = $grid; ratio = $ratio; verdict = $verdict
    })
    if ($verdict -like '불합격*') { Add-Verdict 'A' "$t.$($ci.col)" 'fail' "판별 표본 $disc 행 중 $grid 행이 1/300초 격자" }
    elseif ($verdict -like '경고*') { Add-Verdict 'A' "$t.$($ci.col)" 'warn' "판별 표본 $disc 행 중 $grid 행이 1/300초 격자(섞임)" }
  }
}
Write-Host ("  {0,-30} {1,-26} {2,8} {3,7} {4,8} {5,7} {6,7} {7,7}  {8}" -f '표', '열', '전체', 'NULL', '0.01배수', '판별', '격자', '비율', '판정')
foreach ($x in ($resA | Where-Object { $_.total -gt 0 })) {
  $rt = if ($null -ne $x.ratio) { '{0:P1}' -f $x.ratio } else { '-' }
  Write-Host ("  {0,-30} {1,-26} {2,8} {3,7} {4,8} {5,7} {6,7} {7,7}  {8}" -f $x.table, $x.column, $x.total, $x.nulls, $x.centi, $x.sample, $x.grid, $rt, $x.verdict)
}
$emptyA = @($resA | Where-Object { $_.total -eq 0 }).Count
Write-Host ("  (빈 표의 열 {0}개 생략 · 해당 없음 {1}건)" -f $emptyA, $skipA.Count)
foreach ($s in $skipA) { Write-Host "    · $s" }

# ── (B) 그램 blob TS16 ───────────────────────────────────────────────
#   규격(GramHeader66.cs): [0]태그 2 · [2]StartTS16 · [18]EndTS16 · [34]FrameCount int32 · [38]IntegralTime float
#                          · [42]BinRes double · [50]StartFreq · [58]EndFreq → 66. 본문 = (TS16 + float[BIN]) × FrameCount.
#   TS16(GramTimestamp.cs): [0]연 [2]월 [4]일 [6]시 [8]분 [10]초 (uint16) · [12]fraction(uint32 ns). 리틀엔디언.
Write-Host ""
Write-Host "== (B) 그램 blob TS16 (SQL_TIMESTAMP_STRUCT) =="
$r8Tags = @('L0', 'D0', 'V1', 'V2', 'V3', 'V4', 'DI', 'B0', 'S0', 'A0')   # 수동 계열 — GramHeader66.IsKnownR8Tag 에서 E0~E3 를 뺀 것

function Read-Ts16([byte[]]$b, [int]$o) {
  if ($null -eq $b -or $b.Length -lt $o + 16) { return $null }
  $y = [BitConverter]::ToUInt16($b, $o); $mo = [BitConverter]::ToUInt16($b, $o + 2); $d = [BitConverter]::ToUInt16($b, $o + 4)
  $h = [BitConverter]::ToUInt16($b, $o + 6); $mi = [BitConverter]::ToUInt16($b, $o + 8); $s = [BitConverter]::ToUInt16($b, $o + 10)
  $fr = [BitConverter]::ToUInt32($b, $o + 12)
  $ok = ($y -ge 1 -and $y -le 9999 -and $mo -ge 1 -and $mo -le 12 -and $h -le 23 -and $mi -le 59 -and $s -le 59 -and $fr -lt 1000000000)
  if ($ok) { $ok = ($d -ge 1 -and $d -le [DateTime]::DaysInMonth($y, $mo)) }
  $ticks = $null
  if ($ok) { $ticks = (New-Object DateTime -ArgumentList ([int]$y), ([int]$mo), ([int]$d), ([int]$h), ([int]$mi), ([int]$s)).Ticks + [long][Math]::Floor($fr / 100) }
  [pscustomobject]@{ off4 = [int]$d; frac = [long]$fr; valid = $ok; ticks = $ticks }
}

#   기본 범위 = 우리가 쓰는 표 + 그 표를 FK 로 참조하는 자식표(산출 자식 STD_AI_SPECTROGRAM 등)에서
#   이름에 GRAM 이 든 열(GRAM_FILE · GRAM_DATA · SPECTROGRAM_DATA · CLASSIFI_NB_GRAM_SNIPPET_FILE …).
#   blob 다수가 FILESTREAM 이라 DB 전체를 훑으면 행마다 파일을 연다 — 2026-11-30 NAIMS2_QA 에서
#   전체 범위는 10분 안에 끝나지 않았다. 전부 보려면 -AllBlobs(이 DB 의 모든 varbinary 열).
$blobTables = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
foreach ($t in $tables) { [void]$blobTables.Add($t) }
$fk = Invoke-Rows @'
SELECT DISTINCT OBJECT_NAME(parent_object_id) AS child, OBJECT_NAME(referenced_object_id) AS parent FROM sys.foreign_keys
'@ $null
foreach ($row in $fk.Rows) { if ($tables.Contains([string]$row.parent)) { [void]$blobTables.Add([string]$row.child) } }
$blobCols = @($catalog.Rows | Where-Object {
  $_.typ -in @('varbinary', 'image') -and ([int]$_.ml -eq -1 -or [int]$_.ml -ge 66) -and
  ($AllBlobs -or (([string]$_.col) -like '*GRAM*' -and $blobTables.Contains([string]$_.tbl)))
})
Write-Host ("  훑는 blob 열 {0}개({1})" -f $blobCols.Count, $(if ($AllBlobs) { '전부 — -AllBlobs' } else { '우리가 쓰는 표와 그 FK 자식표의 GRAM 열 — 전부 보려면 -AllBlobs' }))
$resB = New-Object System.Collections.Generic.List[object]
$top = if ($MaxBlobRows -gt 0) { "TOP ($MaxBlobRows) " } else { '' }
#   blob 은 한 번에 통째로 읽는다. SUBSTRING 을 여러 번 쓰면 FILESTREAM 은 그때마다 파일을 연다
#   (2026-11-30 NAIMS2_QA: SUBSTRING 4회판 440초 — 열 6개 · blob 287건).
#   프레임 꼴은 본문 길이와 첫 프레임 자리로 가른다 — 정본(ArGramCodec.ResolveFrameLayout)도 길이로 고른다.
#     A0(AR그램) 정본 = 프레임 TS 없음(float[bin] 만, 하위호환으로 TS 판도 읽는다) ·
#     NB 스니펫·S0 = 프레임마다 [TS16 + float[bin]].
#   프레임 TS 가 없는 blob 은 ③(끝 프레임 == 헤더 끝)이 해당 없음이다.
foreach ($bc in $blobCols) {
  $t = [string]$bc.tbl; $col = [string]$bc.col; $c = Q $col
  $cmdB = $cn.CreateCommand()
  $cmdB.CommandTimeout = 1800
  $cmdB.CommandText = "SELECT $top$c FROM dbo.$(Q $t) WHERE $c IS NOT NULL"
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $scanned = 0; $n = 0; $hdrBad = 0; $inv = 0; $fracBad = 0; $bodyBad = 0; $ampOnly = 0
  $firstNe = 0; $lastNe = 0; $lastChk = 0; $off4Low = 0; $off4Out = 0; $off4N = 0; $tags = @{}
  try {
    $rd = $cmdB.ExecuteReader()
    while ($rd.Read()) {
      $scanned++
      [byte[]]$b = $rd.GetValue(0)
      if ($b.Length -lt 66) { continue }
      $tag = [Text.Encoding]::ASCII.GetString($b, 0, 2)
      if ($r8Tags -notcontains $tag) { continue }
      $n++; $tags[$tag] = 1 + [int]$tags[$tag]
      $st = Read-Ts16 $b 2; $en = Read-Ts16 $b 18
      if (-not $st.valid -or -not $en.valid) { $hdrBad++ }
      elseif ($en.ticks -lt $st.ticks) { $inv++ }
      $fr = @($st, $en)
      foreach ($ts in @($st, $en)) {
        $off4N++
        if ($ts.off4 -le 6) { $off4Low++ }
        if ($ts.off4 -lt 1 -or $ts.off4 -gt 31) { $off4Out++ }
      }
      $fc = [BitConverter]::ToInt32($b, 34)
      $body = [long]$b.Length - 66
      if ($fc -le 0 -or ($body % $fc) -ne 0) { $bodyBad++ }
      else {
        $per = $body / $fc
        $f1 = Read-Ts16 $b 66
        $hasTs = ($per -ge 20) -and (($per - 16) % 4 -eq 0) -and $f1.valid -and ((-not $st.valid) -or [Math]::Abs($f1.ticks - $st.ticks) -le [TimeSpan]::TicksPerDay)
        if (-not $hasTs) { $ampOnly++ }
        else {
          $fl = Read-Ts16 $b ([int](66 + ($fc - 1) * $per))
          $fr += @($f1, $fl)
          $lastChk++
          if (-not ($fl.valid -and $en.valid -and $fl.ticks -eq $en.ticks)) { $lastNe++ }
          if (-not ($st.valid -and $f1.ticks -eq $st.ticks)) { $firstNe++ }
        }
      }
      foreach ($ts in $fr) { if ($ts -and ($ts.frac % 100) -ne 0) { $fracBad++; break } }
    }
    $rd.Close()
  } catch {
    Write-Warning "  $t.$col 읽기 실패 — 건너뜀: $($_.Exception.Message)"
    if ($rd -and -not $rd.IsClosed) { $rd.Close() }
    continue
  }
  Write-Host ("    · {0}.{1}: 읽은 blob {2} · R8 {3} ({4:N1}초)" -f $t, $col, $scanned, $n, $sw.Elapsed.TotalSeconds)
  if ($n -eq 0) { continue }

  $lowRatio = if ($off4N -gt 0) { [double]$off4Low / $off4N } else { 0 }
  $oldPrint = ($off4Out -gt 0) -or ($off4N -ge $MinSample -and $lowRatio -ge 0.95)
  $fail = ($hdrBad + $inv + $fracBad + $lastNe) -gt 0 -or $oldPrint
  $verdict = if ($fail) { '불합격' } else { '정상' }
  if ($oldPrint) { $verdict += ' — 옛 SYSTEMTIME 지문' }
  $tagStr = ($tags.Keys | Sort-Object | ForEach-Object { "$_×$($tags[$_])" }) -join ' '
  $resB.Add([pscustomobject]@{
    table = $t; column = $col; blobs = $n; tags = $tagStr; headerInvalid = $hdrBad; endBeforeStart = $inv
    fractionNot100 = $fracBad; bodyLengthMismatch = $bodyBad; amplitudeOnly = $ampOnly; lastChecked = $lastChk; lastNeEnd = $lastNe
    firstNeStart = $firstNe; off4Samples = $off4N; off4In0to6 = $off4Low; off4OutOf1to31 = $off4Out
    off4LowRatio = $lowRatio; verdict = $verdict
  })
  if ($fail) {
    Add-Verdict 'B' "$t.$col" 'fail' ("헤더 불성립 $hdrBad · 끝<시작 $inv · fraction%100≠0 $fracBad · 끝프레임≠헤더끝 $lastNe/$lastChk · 오프셋4 0~6 {0:P0} 범위밖 $off4Out" -f $lowRatio)
  }
  if ($bodyBad -gt 0) { Add-Verdict 'B' "$t.$col" 'warn' "본문 길이가 FrameCount 로 나뉘지 않는 blob $bodyBad 건 — 프레임을 읽지 못했다" }
}
if ($resB.Count -eq 0) {
  Write-Host "  수동 계열 R8 태그로 시작하는 blob 이 없습니다 — 해당 없음."
} else {
  foreach ($x in $resB) {
    Write-Host ("  {0}.{1}  blob {2} [{3}]  → {4}" -f $x.table, $x.column, $x.blobs, $x.tags, $x.verdict)
    Write-Host ("      ① 헤더 시각 불성립 {0} · 끝<시작 {1}   ② fraction%100≠0 {2}   ③ 끝 프레임≠헤더 끝 {3}/{4} (프레임 TS 없음 {6} — ③ 해당 없음 · 본문 길이 불일치 {5})" -f `
      $x.headerInvalid, $x.endBeforeStart, $x.fractionNot100, $x.lastNeEnd, $x.lastChecked, $x.bodyLengthMismatch, $x.amplitudeOnly)
    Write-Host ("      ④ 오프셋4 표본 {0} · 0~6 {1} ({2:P1}) · 1~31 밖 {3}   (참고) 첫 프레임≠헤더 시작 {4}" -f `
      $x.off4Samples, $x.off4In0to6, $x.off4LowRatio, $x.off4OutOf1to31, $x.firstNeStart)
  }
}

# ── (C) 스니펫 음원 구간 ─────────────────────────────────────────────
#   이름 정본: SnippetAudioRegion.IsColumn — NB=A_START/END_DATETIME, AI·TR=A_START/END_DATETIME_KST.
Write-Host ""
Write-Host "== (C) 스니펫 음원 구간 A_START/END_DATETIME(_KST) =="
$pairs = @(@('A_START_DATETIME', 'A_END_DATETIME'), @('A_START_DATETIME_KST', 'A_END_DATETIME_KST'))
$resC = New-Object System.Collections.Generic.List[object]
foreach ($t in ($colsByTable.Keys | Sort-Object)) {
  foreach ($pr in $pairs) {
    if (-not ((Has-Col $t $pr[0]) -and (Has-Col $t $pr[1]))) { continue }
    $a1 = Q $pr[0]; $a2 = Q $pr[1]
    $hasSnip = (Has-Col $t 'SNIPPET_START_DATETIME') -and (Has-Col $t 'SNIPPET_END_DATETIME')
    $lenCol = @($colsByTable[$t].Keys | Where-Object { $_ -like '*_LENGTH_MICROSEC' }) | Select-Object -First 1
    $hasDet = Has-Col $t 'DET_DATETIME'
    $extra = ''
    if ($hasSnip) {
      $extra += @"
, ISNULL(SUM(CASE WHEN $a1 < SNIPPET_START_DATETIME THEN 1 ELSE 0 END), 0) AS belowStart
, ISNULL(SUM(CASE WHEN $a2 > SNIPPET_END_DATETIME THEN 1 ELSE 0 END), 0) AS aboveEnd
, ISNULL(SUM(CASE WHEN $a1 = SNIPPET_START_DATETIME AND $a2 = SNIPPET_END_DATETIME THEN 1 ELSE 0 END), 0) AS eqSnippet
"@
      if ($lenCol) {
        $lc = Q $lenCol
        $extra += ", ISNULL(SUM(CASE WHEN $a2 > DATEADD(MICROSECOND, CAST($lc AS bigint) % 1000000, DATEADD(SECOND, CAST(CAST($lc AS bigint) / 1000000 AS int), SNIPPET_START_DATETIME)) THEN 1 ELSE 0 END), 0) AS aboveLen"
      }
    }
    if ($hasDet -and -not $hasSnip) {
      $extra += ", ISNULL(SUM(CASE WHEN $a1 IS NOT NULL AND CAST($a1 AS date) <> CAST(DET_DATETIME AS date) THEN 1 ELSE 0 END), 0) AS detDateNe"
    }
    $dt = Invoke-Rows @"
SELECT COUNT_BIG(*) AS total,
       ISNULL(SUM(CASE WHEN $a1 IS NOT NULL AND $a2 IS NOT NULL THEN 1 ELSE 0 END), 0) AS filled,
       ISNULL(SUM(CASE WHEN ($a1 IS NULL AND $a2 IS NOT NULL) OR ($a1 IS NOT NULL AND $a2 IS NULL) THEN 1 ELSE 0 END), 0) AS half,
       ISNULL(SUM(CASE WHEN $a1 > $a2 THEN 1 ELSE 0 END), 0) AS inverted
       $extra
FROM dbo.$(Q $t)
"@ $null
    $r = $dt.Rows[0]
    function Col-Or($row, [string]$name) { if ($row.Table.Columns.Contains($name)) { [long]$row[$name] } else { $null } }
    $x = [pscustomobject]@{
      table = $t; startColumn = $pr[0]; endColumn = $pr[1]; total = [long]$r.total; filled = [long]$r.filled
      halfNull = [long]$r.half; inverted = [long]$r.inverted
      belowSnippetStart = (Col-Or $r 'belowStart'); aboveSnippetEnd = (Col-Or $r 'aboveEnd')
      equalsSnippet = (Col-Or $r 'eqSnippet'); aboveStartPlusLength = (Col-Or $r 'aboveLen'); lengthColumn = $lenCol
      detDateMismatch = (Col-Or $r 'detDateNe'); verdict = ''
    }
    $bad = $x.halfNull + $x.inverted + [long]$x.belowSnippetStart + [long]$x.aboveSnippetEnd + [long]$x.aboveStartPlusLength
    $x.verdict = if ($x.total -eq 0) { '빈 표' } elseif ($bad -gt 0) { '불합격' } else { '정상' }
    $resC.Add($x)
    if ($bad -gt 0) { Add-Verdict 'C' "$t.$($pr[0])" 'fail' "반쪽 NULL $($x.halfNull) · 시작>끝 $($x.inverted) · 스니펫 시작 전 $($x.belowSnippetStart) · 스니펫 끝 뒤 $($x.aboveSnippetEnd) · 시작+길이 뒤 $($x.aboveStartPlusLength)" }
    if ($hasSnip -and $x.filled -gt 0 -and $x.equalsSnippet -lt $x.filled) {
      Add-Verdict 'C' "$t.$($pr[0])" 'warn' "채워진 $($x.filled) 행 중 스니펫 시각과 다른 행 $($x.filled - $x.equalsSnippet) — 레거시 이관 행이면 같아야 한다(클라이언트 행이면 정상일 수 있다)"
    }
    if ([long]$x.detDateMismatch -gt 0) { Add-Verdict 'C' "$t.$($pr[0])" 'warn' "DET_DATETIME 과 날짜가 다른 행 $($x.detDateMismatch)" }
  }
}
if ($resC.Count -eq 0) {
  Write-Host "  음원 구간 열(A_START/END_DATETIME · *_KST)이 있는 표가 없습니다 — 해당 없음(11-05 삭제 전 구세대일 수 있다)."
} else {
  foreach ($x in $resC) {
    Write-Host ("  {0}.{1}/{2}  전체 {3} · 채움 {4} · 반쪽 NULL {5} · 시작>끝 {6}  → {7}" -f $x.table, $x.startColumn, $x.endColumn, $x.total, $x.filled, $x.halfNull, $x.inverted, $x.verdict)
    if ($null -ne $x.equalsSnippet) {
      $lenTxt = if ($x.lengthColumn) { "시작+$($x.lengthColumn) 뒤 $($x.aboveStartPlusLength)" } else { '길이 열 없음 — 상한은 SNIPPET_END_DATETIME' }
      Write-Host ("      스니펫 시작 전 {0} · 스니펫 끝 뒤 {1} · {2} · 스니펫 시각과 같음 {3}/{4}" -f $x.belowSnippetStart, $x.aboveSnippetEnd, $lenTxt, $x.equalsSnippet, $x.filled)
    } elseif ($null -ne $x.detDateMismatch) {
      Write-Host ("      스니펫 시각 열 없음 — DET_DATETIME 날짜와 다름 {0}/{1}" -f $x.detDateMismatch, $x.filled)
    } else {
      Write-Host  "      스니펫 시각 열·DET_DATETIME 없음 — 시작≤끝만 봤다."
    }
  }
}

# ── (D) 유니크 인덱스 키의 NULL ──────────────────────────────────────
Write-Host ""
Write-Host "== (D) 유니크 인덱스 키의 NULL 허용 열 (우리가 쓰는 표) =="
$idx = Invoke-Rows @'
SELECT t.name AS tbl, i.name AS idx, i.has_filter AS hf, i.filter_definition AS fd,
       c.name AS col, c.is_nullable AS nb, ic.key_ordinal AS ko
FROM sys.indexes i
JOIN sys.tables t ON t.object_id = i.object_id
JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.is_unique = 1 AND i.is_primary_key = 0 AND t.schema_id = SCHEMA_ID(N'dbo')
ORDER BY t.name, i.name, ic.key_ordinal
'@ $null
$resD = New-Object System.Collections.Generic.List[object]
$groups = $idx.Rows | Where-Object { $tables.Contains([string]$_.tbl) } | Group-Object -Property { "$($_.tbl)|$($_.idx)" }
foreach ($g in $groups) {
  $rows = @($g.Group)
  $t = [string]$rows[0].tbl; $iname = [string]$rows[0].idx
  $keys = @($rows | ForEach-Object { [string]$_.col })
  foreach ($kc in @($rows | Where-Object { [bool]$_.nb })) {
    $col = [string]$kc.col
    if ([bool]$rows[0].hf) {
      $resD.Add([pscustomobject]@{ table = $t; index = $iname; keys = ($keys -join ','); column = $col; nulls = $null; parentsWithNull = $null; verdict = "필터 인덱스($($rows[0].fd)) — 해당 없음" })
      continue
    }
    $others = @($keys | Where-Object { $_ -ne $col })
    $grp = if ($others.Count -gt 0) { "COUNT(DISTINCT CONCAT(" + (($others | ForEach-Object { "$(Q $_), N'|'" }) -join ', ') + "))" } else { 'CASE WHEN COUNT(*) > 0 THEN 1 ELSE 0 END' }
    $dt = Invoke-Rows "SELECT COUNT_BIG(*) AS n, $grp AS parents FROM dbo.$(Q $t) WHERE $(Q $col) IS NULL" $null
    $nn = [long]$dt.Rows[0].n; $pp = [long]$dt.Rows[0].parents
    $isTime = $ssTimeNames.Contains($col)
    $verdict = if ($nn -eq 0) { '정상' } elseif ($isTime) { '불합격' } else { '경고(보고)' }
    $resD.Add([pscustomobject]@{ table = $t; index = $iname; keys = ($keys -join ','); column = $col; nulls = $nn; parentsWithNull = $pp; verdict = $verdict })
    if ($nn -gt 0) {
      $lvl = if ($isTime) { 'fail' } else { 'warn' }
      Add-Verdict 'D' "$t.$col" $lvl "유니크 인덱스 $iname 키 열에 NULL $nn 행(부모 $pp 곳) — 그 부모에 NULL 행을 하나 더 넣으면 중복 키"
    }
  }
}
if ($resD.Count -eq 0) {
  Write-Host "  NULL 허용 키 열을 가진 유니크 인덱스가 없습니다 — 해당 없음."
} else {
  foreach ($x in $resD) {
    $nTxt = if ($null -ne $x.nulls) { "NULL $($x.nulls) 행 · 부모 $($x.parentsWithNull) 곳" } else { '-' }
    Write-Host ("  {0,-26} {1,-44} ({2})  {3}: {4}  → {5}" -f $x.table, $x.index, $x.keys, $x.column, $nTxt, $x.verdict)
  }
}
$cn.Close()

# ── 저장 ─────────────────────────────────────────────────────────────
if ($Out) {
  $payload = [pscustomobject]@{
    server = $Server; database = $Database; takenAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK')
    ssTimeColumns = $ssKinds; gridA = $resA; gramB = $resB; audioC = $resC; uniqueNullD = $resD; verdicts = $verdicts
  }
  $json = $payload | ConvertTo-Json -Depth 5
  [System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($Out), $json, (New-Object System.Text.UTF8Encoding $false))
  Write-Host ""
  Write-Host "  결과 → $Out"
}

# ── 증분 판정 (-Compare) ─────────────────────────────────────────────
#   타겟에 이관 전부터 있던 행(앞선 이관본·클라이언트 행)은 이 점검에서 이미 불합격일 수 있다.
#   그 위에 이관을 얹으면 절대 수치로는 "우리가 새로 넣은 행" 을 가를 수 없으므로,
#   이관 전 -Out 스냅숏과 비교해 **늘어난 몫만** 판정한다(check_zero_rows.ps1 과 같은 태도).
#   -Compare 를 주면 판정·종료코드는 증분만으로 정한다. 절대 수치는 위에 보고로 남는다.
if ($Compare) {
  Write-Host ""
  Write-Host "== 이관 전 대비 증분 =="
  function Index-Prev($list, [string[]]$keys) {
    $h = @{}
    foreach ($x in @($list)) { if ($x) { $h[(($keys | ForEach-Object { [string]$x.$_ }) -join '.')] = $x } }
    return $h
  }
  function D($now, $old, [string]$f) { [long]$now.$f - $(if ($old) { [long]$old.$f } else { 0 }) }
  $verdicts = New-Object System.Collections.Generic.List[object]
  Write-Host ("  스냅숏 {0} ({1})" -f $Compare, $prev.takenAt)

  $pA = Index-Prev $prev.gridA @('table', 'column')
  foreach ($x in $resA) {
    $o = $pA["$($x.table).$($x.column)"]
    $dTot = D $x $o 'total'; $dS = D $x $o 'sample'; $dG = D $x $o 'grid'
    if ($dTot -eq 0 -and $dS -eq 0) { continue }
    $r = if ($dS -gt 0) { [double]$dG / $dS } else { $null }
    $v = if ($dS -le 0) { '판별 표본 증분 없음' } elseif ($r -ge 0.99 -and $dS -ge 3) { '불합격 — 새 행이 1/300초 격자' } elseif ($dG -gt 0) { '경고 — 새 행 일부가 격자' } else { '정상' }
    Write-Host ("  (A) {0}.{1}: 행 +{2} · 판별 +{3} · 격자 +{4}  → {5}" -f $x.table, $x.column, $dTot, $dS, $dG, $v)
    if ($v -like '불합격*') { Add-Verdict 'A' "$($x.table).$($x.column)" 'fail' "새 판별 표본 $dS 행 중 $dG 행이 1/300초 격자" }
    elseif ($v -like '경고*') { Add-Verdict 'A' "$($x.table).$($x.column)" 'warn' "새 판별 표본 $dS 행 중 $dG 행이 1/300초 격자" }
  }
  $pB = Index-Prev $prev.gramB @('table', 'column')
  foreach ($x in $resB) {
    $o = $pB["$($x.table).$($x.column)"]
    $dN = D $x $o 'blobs'
    $bad = (D $x $o 'headerInvalid') + (D $x $o 'endBeforeStart') + (D $x $o 'fractionNot100') + (D $x $o 'lastNeEnd') + (D $x $o 'off4OutOf1to31')
    if ($dN -eq 0 -and $bad -eq 0) { continue }
    $v = if ($bad -gt 0) { '불합격' } else { '정상' }
    Write-Host ("  (B) {0}.{1}: blob +{2} · 헤더 불성립 +{3} · fraction%100≠0 +{4} · 끝 프레임≠헤더 끝 +{5} (검사 +{6}) · 오프셋4 범위밖 +{7}  → {8}" -f `
      $x.table, $x.column, $dN, (D $x $o 'headerInvalid'), (D $x $o 'fractionNot100'), (D $x $o 'lastNeEnd'), (D $x $o 'lastChecked'), (D $x $o 'off4OutOf1to31'), $v)
    if ($bad -gt 0) { Add-Verdict 'B' "$($x.table).$($x.column)" 'fail' "새 blob $dN 건에서 TS16 이상 $bad 건" }
  }
  $pC = Index-Prev $prev.audioC @('table', 'startColumn')
  foreach ($x in $resC) {
    $o = $pC["$($x.table).$($x.startColumn)"]
    $dF = D $x $o 'filled'
    $bad = (D $x $o 'halfNull') + (D $x $o 'inverted') + (D $x $o 'belowSnippetStart') + (D $x $o 'aboveSnippetEnd') + (D $x $o 'aboveStartPlusLength')
    $dEq = D $x $o 'equalsSnippet'
    if ((D $x $o 'total') -eq 0 -and $bad -eq 0) { continue }
    $v = if ($bad -gt 0) { '불합격' } else { '정상' }
    $eqTxt = if ($null -ne $x.equalsSnippet) { " · 스니펫 시각과 같음 +$dEq" } else { '' }
    Write-Host ("  (C) {0}.{1}: 행 +{2} · 채움 +{3}{4} · 범위 위반 +{5}  → {6}" -f $x.table, $x.startColumn, (D $x $o 'total'), $dF, $eqTxt, $bad, $v)
    if ($bad -gt 0) { Add-Verdict 'C' "$($x.table).$($x.startColumn)" 'fail' "새 행에서 범위 위반 $bad 건" }
    if ($null -ne $x.equalsSnippet -and $dF -gt 0 -and $dEq -lt $dF) { Add-Verdict 'C' "$($x.table).$($x.startColumn)" 'warn' "새로 채운 $dF 행 중 스니펫 시각과 다른 행 $($dF - $dEq) — 레거시 이관 행은 같아야 한다" }
  }
  foreach ($x in $resD) {
    if ($x.nulls -gt 0 -and $x.verdict -eq '불합격') { Add-Verdict 'D' "$($x.table).$($x.column)" 'fail' "유니크 인덱스 $($x.index) 키 열에 NULL $($x.nulls) 행" }
  }
}

# ── 판정 ─────────────────────────────────────────────────────────────
$fails = @($verdicts | Where-Object { $_.level -eq 'fail' })
$warns = @($verdicts | Where-Object { $_.level -eq 'warn' })
Write-Host ""
$basis = if ($Compare) { '증분 기준' } else { '절대 기준 — 이관 전부터 있던 행 포함' }
Write-Host ("== 판정({2}): 불합격 {0} · 경고 {1} ==" -f $fails.Count, $warns.Count, $basis)
foreach ($v in $fails) { Write-Host ("  ✗ ({0}) {1}: {2}" -f $v.check, $v.target, $v.message) }
foreach ($v in $warns) { Write-Host ("  ! ({0}) {1}: {2}" -f $v.check, $v.target, $v.message) }

if ($fails.Count -eq 0) {
  Write-Host ""
  Write-Host "불합격 없음."
  exit 0
}
Write-Host ""
if ($Required) {
  Write-Error "시간값 점검 불합격 $($fails.Count) 건. 공식 이관 판정 실패." -ErrorAction Continue
  exit 2
}
Write-Warning "시간값 점검 불합격 $($fails.Count) 건. 기본값이라 통과시킵니다 — 공식 이관에서는 -Required 로 막힙니다."
exit 0
