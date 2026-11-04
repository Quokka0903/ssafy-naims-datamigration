<#
  NAIMS2 타겟 스키마 덤프 (열·PK·FK·행수).

  인증:
    기본은 Windows 통합인증이다 — 개발 DB(192.168.200.205)는 이것으로 붙는다.
    SQL 인증이 필요하면 -SqlAuth 를 주고, 비밀번호는 $env:NAIMS2_PW 로 넘기거나
    실행 중 입력받는다. 비밀번호는 스크립트에 두지 않는다(이 저장소는 git 추적 대상).

  출력:
    기본은 이 스크립트 옆(docs/schema/naims2_schema.txt)이다.
    -Out 으로 다른 경로를 줄 수 있다.
    -Json 이면 같은 이름의 .json 도 쓴다. JSON 의 열마다 default(DEFAULT 정의 문자열, 없으면 null)가
    들어 있다 — .txt 형식은 바꾸지 않았다(문서 파이프라인이 읽는다).
    왜 default 를 싣나: 2026-11-03 enum DEFAULT 0 규칙 이후 "INSERT 에서 빠진 enum 열" 은
    DEFAULT 0 = 결함 행이 된다. DB 없이 그것을 잡는 단위시험(InsertColumnAuditTests)이 이 값을 본다.

  예)
    .\dump_naims2.ps1
    .\dump_naims2.ps1 -Server localhost -Database NAIMS2_OfflineSim -Out ..\..\tmp\sim.txt
    .\dump_naims2.ps1 -SqlAuth -User NAIMS2DB
#>
[CmdletBinding()]
param(
  [string]$Server   = '192.168.200.205',
  [string]$Database = 'NAIMS2',
  [string]$Out,
  [switch]$SqlAuth,
  [string]$User     = 'NAIMS2DB',
  [switch]$Json
)

$ErrorActionPreference = 'Stop'

if (-not $Out) {
  $Out = Join-Path $PSScriptRoot 'naims2_schema.txt'
}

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
  # 통합인증. 개발 DB 의 현행 접속 방식이다(sqlcmd -E -C 와 동일).
  $cs = "Server=$Server;Database=$Database;Integrated Security=SSPI;" +
        "Encrypt=true;TrustServerCertificate=true;Connect Timeout=20;"
}

$cn = New-Object System.Data.SqlClient.SqlConnection $cs
$cn.Open()
$authLabel = if ($SqlAuth) { 'SQL 인증' } else { '통합인증' }
Write-Host ("접속: {0} / {1} ({2})" -f $Server, $Database, $authLabel)

$cmd = $cn.CreateCommand()
$cmd.CommandText = @'
SELECT t.name AS tbl, c.column_id, c.name AS col,
       ty.name AS typ, c.max_length AS ml, c.precision AS pr, c.scale AS sc,
       c.is_nullable AS nb, c.is_identity AS idt, c.is_computed AS cmp,
       dc.definition AS dflt
FROM sys.tables t
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
ORDER BY t.name, c.column_id
'@
$r = $cmd.ExecuteReader()
$sb = New-Object System.Text.StringBuilder
$cols = New-Object System.Collections.Generic.List[object]
$last = ""
while ($r.Read()) {
  $tbl = [string]$r["tbl"]
  if ($tbl -ne $last) { [void]$sb.AppendLine(""); [void]$sb.AppendLine("### TABLE: $tbl"); $last = $tbl }
  $typ = [string]$r["typ"]; $ml = [int]$r["ml"]; $pr = [int]$r["pr"]; $sc = [int]$r["sc"]
  $t2 = $typ
  if ($typ -match '^(varchar|char|binary|varbinary)$') {
    if ($ml -eq -1) { $t2 = "$typ(max)" } else { $t2 = "$typ($ml)" }
  } elseif ($typ -match '^(nvarchar|nchar)$') {
    if ($ml -eq -1) { $t2 = "$typ(max)" } else { $t2 = "$typ($($ml/2))" }
  } elseif ($typ -match '^(decimal|numeric)$') { $t2 = "$typ($pr,$sc)" }
  $flags = ""
  if (-not [bool]$r["nb"]) { $flags += " NOT NULL" }
  if ([bool]$r["idt"]) { $flags += " IDENTITY" }
  if ([bool]$r["cmp"]) { $flags += " COMPUTED" }
  [void]$sb.AppendLine(("{0}`t{1}{2}" -f $r["col"], $t2, $flags))
  $dflt = if ($r["dflt"] -is [DBNull]) { $null } else { [string]$r["dflt"] }
  $cols.Add([pscustomobject]@{
    table = $tbl; column = [string]$r["col"]; type = $t2
    nullable = [bool]$r["nb"]; identity = [bool]$r["idt"]; computed = [bool]$r["cmp"]
    default = $dflt
  })
}
$r.Close()

$cmd2 = $cn.CreateCommand()
$cmd2.CommandText = @'
SELECT t.name AS tbl, c.name AS col
FROM sys.indexes i
JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
JOIN sys.tables t ON t.object_id=i.object_id
WHERE i.is_primary_key = 1
ORDER BY t.name, ic.key_ordinal
'@
$r2 = $cmd2.ExecuteReader()
[void]$sb.AppendLine(""); [void]$sb.AppendLine("## PRIMARY KEYS")
while ($r2.Read()) { [void]$sb.AppendLine(("{0}.{1}" -f $r2["tbl"], $r2["col"])) }
$r2.Close()

$cmd3 = $cn.CreateCommand()
$cmd3.CommandText = @'
SELECT tp.name AS child, cp.name AS childcol, tr.name AS parent, cr.name AS parentcol
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id=fk.object_id
JOIN sys.tables tp ON tp.object_id=fkc.parent_object_id
JOIN sys.columns cp ON cp.object_id=fkc.parent_object_id AND cp.column_id=fkc.parent_column_id
JOIN sys.tables tr ON tr.object_id=fkc.referenced_object_id
JOIN sys.columns cr ON cr.object_id=fkc.referenced_object_id AND cr.column_id=fkc.referenced_column_id
ORDER BY tp.name, cp.name
'@
$r3 = $cmd3.ExecuteReader()
[void]$sb.AppendLine(""); [void]$sb.AppendLine("## FOREIGN KEYS")
while ($r3.Read()) { [void]$sb.AppendLine(("{0}.{1} -> {2}.{3}" -f $r3["child"], $r3["childcol"], $r3["parent"], $r3["parentcol"])) }
$r3.Close()

$cmd4 = $cn.CreateCommand()
$cmd4.CommandText = @'
SELECT t.name, SUM(p.rows) AS n
FROM sys.tables t
JOIN sys.partitions p ON p.object_id=t.object_id AND p.index_id IN (0,1)
GROUP BY t.name ORDER BY t.name
'@
$r4 = $cmd4.ExecuteReader()
[void]$sb.AppendLine(""); [void]$sb.AppendLine("## ROW COUNTS")
while ($r4.Read()) { [void]$sb.AppendLine(("{0}`t{1}" -f $r4["name"], $r4["n"])) }
$r4.Close()
$cn.Close()

[System.IO.File]::WriteAllText($Out, $sb.ToString(), (New-Object System.Text.UTF8Encoding $false))

$nTbl = ([regex]::Matches($sb.ToString(), '### TABLE:')).Count
Write-Host ("표 {0}개 / 열 {1}개 → {2}" -f $nTbl, $cols.Count, $Out)

if ($Json) {
  $jp = [System.IO.Path]::ChangeExtension($Out, '.json')
  $payload = [pscustomobject]@{
    server = $Server; database = $Database
    dumpedAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK')
    tableCount = $nTbl; columnCount = $cols.Count
    columns = $cols
  }
  # utf8NoBOM 은 pwsh 7 전용이다 — .NET 으로 써서 Windows PowerShell 5.1 에서도 같은 바이트가 나오게 한다.
  $jsonText = $payload | ConvertTo-Json -Depth 5 -Compress
  [System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($jp), $jsonText, (New-Object System.Text.UTF8Encoding $false))
  Write-Host ("열 단위 JSON → {0}" -f $jp)
}
