using System.Data;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 이관 직후 문자열 패딩 오염 자체 검증(<see cref="DbToDbExecutor"/> 에서 분리).
/// 커밋 전에 같은 트랜잭션 안에서 본다.
/// </summary>
internal sealed class StringPaddingVerifier
{
    private readonly Action<string> _log;
    private readonly SqlConnection? _tcn;
    private readonly SqlTransaction? _tx;
    private readonly TargetSchema _tgt;

    /// <param name="log">진행 로그 싱크.</param>
    /// <param name="tcn">공유 타겟 연결.</param>
    /// <param name="tx">Trial · Commit 트랜잭션.</param>
    /// <param name="tgt">타겟 스키마(문자열 컬럼 목록).</param>
    internal StringPaddingVerifier(Action<string> log, SqlConnection? tcn, SqlTransaction? tx, TargetSchema tgt)
    {
        _log = log;
        _tcn = tcn;
        _tx = tx;
        _tgt = tgt;
    }
    // ── 자체 검증: 문자열 패딩 ────────────────────────────────────
    // [NAIMS-ISSUE:CHAR-PADDING] [찾기:패딩검증]
    /// <summary>
    /// 이관 대상 타겟 테이블의 모든 문자열 컬럼을 훑어 공백 패딩 오염이 남았는지 확인한다.
    /// 커밋 전 같은 트랜잭션 안에서 실행하므로 <b>이번 실행이 넣은 행까지</b> 보인다.
    /// 1건이라도 있으면 예외를 던진다 → 호출부(RunAsync)의 catch 가 롤백한다.
    ///
    /// 두 가지를 본다.
    ///   · 유형 A(값 + 후행 공백) : DATALENGTH(c) &gt; DATALENGTH(RTRIM(c))
    ///   · 유형 B(공백만 저장)    : DATALENGTH(c) &gt; 0 AND LEN(c) = 0
    ///
    /// 판정에 <c>LEN(c) &lt; DATALENGTH(c)</c> 를 쓰면 안 된다 — varchar 에 든 한글은 1글자가
    /// 2바이트라 정상 데이터가 대량 오탐된다. 반드시 RTRIM 결과와 바이트 길이를 대조할 것.
    /// </summary>
    /// <param name="plans">이번 실행의 테이블 계획(타겟 테이블 목록을 여기서 뽑는다).</param>
    /// <param name="ct">취소 토큰.</param>
    /// <exception cref="InvalidOperationException">오염이 1건이라도 남아 있을 때.</exception>
    internal async Task VerifyNoStringPaddingAsync(IReadOnlyList<TablePlan> plans, CancellationToken ct)
    {
        var tables = plans.Select(p => p.TargetTable)
                          .Distinct(StringComparer.OrdinalIgnoreCase)
                          .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                          .ToList();

        var probes = BuildProbes(tables);
        if (probes.Count == 0) return;

        var bad = await RunProbesAsync(probes, ct);
        if (bad.Count == 0)
        {
            _log($"✔ 문자열 패딩 검증 통과 — {tables.Count}개 테이블 / {probes.Count}개 문자열 컬럼, 오염 0건");
            return;
        }

        _log($"!! 문자열 패딩 오염 {bad.Count}개 컬럼 — 커밋하지 않고 롤백합니다.");
        foreach (var b in bad.OrderByDescending(x => x.Pad + x.Blank).Take(20))
            _log($"   · {b.T}.{b.C}: 후행공백 {b.Pad}건, 공백만 {b.Blank}건");
        if (bad.Count > 20) _log($"   · … 외 {bad.Count - 20}개 컬럼");

        long totalPad = bad.Sum(b => b.Pad), totalBlank = bad.Sum(b => b.Blank);
        throw new InvalidOperationException(
            $"문자열 패딩 오염이 남아 있습니다 — {bad.Count}개 컬럼 / 후행공백 {totalPad}건 · 공백만 {totalBlank}건. " +
            "이관 코드의 정규화 누락(LegacyText 미경유)이거나, 이번 실행 이전에 적재된 기존 행입니다. " +
            "기존 행이면 백필 스크립트(sql/backfill_trim_padding.sql)를 먼저 돌린 뒤 다시 실행하십시오.");
    }

    /// <summary>문자열 컬럼마다 "후행 공백 행 수 · 공백만 있는 행 수" 를 세는 SELECT 한 줄씩.</summary>
    private List<string> BuildProbes(IReadOnlyList<string> tables)
    {
        var probes = new List<string>();
        foreach (var t in tables)
            foreach (var c in _tgt.Columns(t))
            {
                if (!IsTextType(c.DataType)) continue;
                probes.Add(
                    $"SELECT '{t}' T,'{c.Name}' C," +
                    $"SUM(CASE WHEN DATALENGTH([{c.Name}])>DATALENGTH(RTRIM([{c.Name}])) THEN 1 ELSE 0 END) PAD," +
                    $"SUM(CASE WHEN DATALENGTH([{c.Name}])>0 AND LEN([{c.Name}])=0 THEN 1 ELSE 0 END) BLANK " +
                    $"FROM [{t}]");
            }
        return probes;
    }

    /// <summary>점검 SELECT 를 묶어 실행하고 오염이 있는 컬럼만 돌려준다.</summary>
    private async Task<List<(string T, string C, long Pad, long Blank)>> RunProbesAsync(
        List<string> probes, CancellationToken ct)
    {
        // 한 문장에 컬럼 수만큼 UNION ALL 이 붙는다. 너무 길어지지 않게 나눠 실행한다.
        const int ChunkSize = 40;
        var bad = new List<(string T, string C, long Pad, long Blank)>();
        for (int i = 0; i < probes.Count; i += ChunkSize)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = probes.Skip(i).Take(ChunkSize);
            await using var cmd = _tcn!.CreateCommand();
            if (_tx != null) cmd.Transaction = _tx;
            cmd.CommandText = string.Join(" UNION ALL ", chunk);
            // 이 점검은 커밋 직전, 같은 트랜잭션 안에서 표 전체를 훑는다. 기본 30초 제한이면 큰 표에서 시간 초과로
            // 이미 끝난 이관 전체가 롤백된다 — 다른 대량 질의(재구축 비우기 300초)와 같은 자릿수의 여유를 준다.
            cmd.CommandTimeout = 600;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                long pad = r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2));
                long blank = r.IsDBNull(3) ? 0 : Convert.ToInt64(r.GetValue(3));
                if (pad > 0 || blank > 0)
                    bad.Add((Convert.ToString(r.GetValue(0)) ?? "",
                             Convert.ToString(r.GetValue(1)) ?? "", pad, blank));
            }
        }
        return bad;
    }

    /// <summary>타겟 컬럼이 문자열 타입인지(패딩 검증 대상 판정용).</summary>
    private static bool IsTextType(string dataType) => dataType.ToLowerInvariant() is
        "varchar" or "nvarchar" or "char" or "nchar";
}
