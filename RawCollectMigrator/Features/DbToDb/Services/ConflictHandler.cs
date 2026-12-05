using System.Data;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 멱등 충돌 처리(<see cref="DbToDbExecutor"/> 에서 분리). 타겟에 이미 있는 행과 넣으려던 값을 맞대
/// 다른 점을 남기고, 사람이 정해 둔 결정(유지 · 덮어쓰기 · 지정 값)이 있으면 그대로 실행한다.
/// </summary>
internal sealed class ConflictHandler
{
    private readonly DbToDbOptions _opt;
    private readonly Action<string> _log;
    private readonly SqlConnection? _tcn;
    private readonly SqlTransaction? _tx;
    private readonly InsertValueBuilder _values;
    private readonly TargetRowStore _store;

    /// <param name="opt">이관 옵션(충돌 결정 목록 포함).</param>
    /// <param name="log">진행 로그 싱크.</param>
    /// <param name="tcn">공유 타겟 연결.</param>
    /// <param name="tx">Trial · Commit 트랜잭션.</param>
    /// <param name="values">넣으려던 값을 다시 산출하는 값 산출기.</param>
    /// <param name="store">기존 타겟 행을 읽는 저장소.</param>
    internal ConflictHandler(DbToDbOptions opt, Action<string> log, SqlConnection? tcn, SqlTransaction? tx,
                             InsertValueBuilder values, TargetRowStore store)
    {
        _opt = opt;
        _log = log;
        _tcn = tcn;
        _tx = tx;
        _values = values;
        _store = store;
    }
    // ══════════ [찾기:충돌해결] 멱등 충돌 ══════════
    // [NAIMS-ISSUE:IDEMPOTENT-CONFLICT]
    //   "이미 있으니 넘어간다" 는 안전하지만, 소스를 고쳐도 반영되지 않는다는 뜻이기도 하다.
    //   반대로 늘 덮어쓰면 타겟에서 손본 내용이 조용히 사라진다. 어느 쪽도 도구가 정할 일이 아니라,
    //   리허설에서 <무엇이 달라지는지> 먼저 보여 주고 실제 이관 전에 사람이 고르게 한다.

    /// <summary>한 번 실행에서 기록할 충돌 상한 — 이건 사람이 하나씩 보고 정할 목록이다.</summary>
    private const int ConflictSampleLimit = 300;

    internal DbToDbOptions.ConflictDecision? ConflictFor(string sourceTable, long srcPk) =>
        _opt.ConflictDecisions.Count > 0
        && _opt.ConflictDecisions.TryGetValue(DbToDbOptions.ConflictKey(sourceTable, srcPk), out var d)
            ? d : null;

    /// <summary>기존 타겟 행과 "넣으려던 값"을 맞대 본다. 다른 것이 있으면 충돌로 남긴다.</summary>
    internal async Task NoteConflictAsync(
        TablePlan plan, IReadOnlyList<TargetColumn> insertable,
        IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long srcPk, long targetId,
        TableResult res, CancellationToken ct)
    {
        if (res.Conflicts.Count >= ConflictSampleLimit) return;
        try
        {
            var (cols, vals) = _values.BuildInsert(plan, insertable, tgtToSrc, row, srcPk);
            if (cols.Count == 0) return;

            var current = await _store.ReadTargetRowAsync(plan.TargetTable, cols, targetId, ct);
            if (current == null) return;

            var c = new ConflictRef
            {
                SourceTable = plan.SourceTable, TargetTable = plan.TargetTable,
                SourcePk = srcPk, TargetRecordId = targetId,
            };
            for (int i = 0; i < cols.Count; i++)
            {
                if (!current.TryGetValue(cols[i], out var now)) continue;
                if (SameForConflict(now, vals[i])) continue;
                c.Diffs.Add((cols[i], ShowVal(now), ShowVal(vals[i])));
            }
            // 값까지 같으면 정할 것이 없다 — 목록에 올리지 않는다.
            if (c.Diffs.Count > 0) res.Conflicts.Add(c);
        }
        catch (RowSkip) { /* 어차피 넣지 못할 행이면 충돌도 아니다 */ }
        catch (Exception ex) { _log($"  · 충돌 확인 실패(PK={srcPk}): {ex.Message}"); }
    }

    /// <summary>사람이 정한 대로 타겟 행을 갱신한다. 성공하면 true.</summary>
    internal async Task<bool> OverwriteAsync(
        TablePlan plan, IReadOnlyList<TargetColumn> insertable,
        IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long srcPk, long targetId,
        DbToDbOptions.ConflictDecision decision, TableResult res, CancellationToken ct)
    {
        try
        {
            var (cols, vals) = _values.BuildInsert(plan, insertable, tgtToSrc, row, srcPk);
            if (cols.Count == 0) return false;

            // '새 값' 이면 사람이 적어 넣은 값이 소스 값보다 앞선다.
            if (decision.Action == DbToDbOptions.ConflictDecision.NewValue && decision.Values is { } uv)
                for (int i = 0; i < cols.Count; i++)
                    if (uv.TryGetValue(cols[i], out var v)) vals[i] = string.IsNullOrEmpty(v) ? null : v;

            // RECORD_ID 는 건드리지 않는다 — 자식들이 이 번호로 붙어 있다.
            var setCols = new List<string>(); var setVals = new List<object?>();
            for (int i = 0; i < cols.Count; i++)
            {
                if (cols[i].Equals("RECORD_ID", StringComparison.OrdinalIgnoreCase)) continue;
                setCols.Add(cols[i]); setVals.Add(vals[i]);
            }
            if (setCols.Count == 0) return false;

            await using var cmd = _tcn!.CreateCommand();
            if (_tx != null) cmd.Transaction = _tx;
            cmd.CommandText = $"UPDATE [{plan.TargetTable}] SET " +
                string.Join(", ", setCols.Select((c, i) => $"[{c}] = @p{i}")) +
                " WHERE RECORD_ID = @rid";
            for (int i = 0; i < setVals.Count; i++)
            {
                // [NAIMS-ISSUE:CHAR-PADDING] 덮어쓰기도 타겟에 쓰는 경로다. 여기에는 사람이
                //   해결 창에 <b>직접 입력한</b> 값도 섞여 들어오므로(붙여넣기로 공백이 딸려온다)
                //   INSERT 와 같은 규칙을 태운다.
                var p = cmd.Parameters.AddWithValue("@p" + i, LegacyText.NormalizeValue(setVals[i]) ?? DBNull.Value);
                // [찾기:시각정밀도] 시각 타입도 INSERT 와 같게 고정한다(SqlTime).
                SqlTime.CoerceDateTime2(p);
            }
            cmd.Parameters.AddWithValue("@rid", targetId);
            cmd.CommandTimeout = 120;
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (RowSkip rs)
        {
            res.Errors.Add($"행 PK={srcPk} 덮어쓰기 불가: {rs.Message}");
            return false;
        }
        catch (Exception ex)
        {
            res.Errors.Add($"행 PK={srcPk} 덮어쓰기 실패: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 충돌 판정용 값 비교. 이관이 만든 값끼리 맞대는 것이라 단위·말머리 변환은 이미 끝나 있다.
    /// 남는 것은 표현 차이뿐이므로, 바이트·공백·부동소수 오차만 흡수한다.
    /// </summary>
    internal static bool SameForConflict(object? a, object? b)
    {
        bool na = a is null or DBNull, nb = b is null or DBNull;
        if (na || nb) return na && nb;
        if (a is byte[] ba && b is byte[] bb) return ba.AsSpan().SequenceEqual(bb);
        if (a is DateTime da && b is DateTime db) return Math.Abs((da - db).TotalSeconds) < 1.0;
        if (IsNumeric(a) && IsNumeric(b))
        {
            double x = Convert.ToDouble(a), y = Convert.ToDouble(b);
            return Math.Abs(x - y) <= Math.Max(1e-6, Math.Max(Math.Abs(x), Math.Abs(y)) * 1e-6);
        }
        return string.Equals(Convert.ToString(a)?.Trim(), Convert.ToString(b)?.Trim(),
                             StringComparison.Ordinal);
    }

    internal static string ShowVal(object? v) => v switch
    {
        null or DBNull => "(없음)",
        byte[] b => $"({b.Length:N0} 바이트)",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss"),
        _ => Convert.ToString(v) ?? "",
    };
}
