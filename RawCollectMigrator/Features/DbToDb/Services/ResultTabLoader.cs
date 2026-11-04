using System.Data;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Views;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 결과 창의 테이블 탭 하나를 채운다: 소스 · 타겟 행을 (소스 PK → 타겟 RECORD_ID) 짝 순서대로 나란히 읽고,
/// 컬럼 대응을 만든다. 암호화 컬럼은 복호화 컨텍스트가 있으면 복호값으로 읽는다.
/// </summary>
public sealed class ResultTabLoader
{
    private readonly DbToDbOptions _opt;
    private readonly CryptoContext _crypto = new();
    private Task? _cryptoProbeTask;

    public ResultTabLoader(DbToDbOptions opt) => _opt = opt;

    /// <summary>탭을 읽어 채운다. 실패는 탭의 요약 문구로 남긴다.</summary>
    public async Task LoadAsync(ResultTabItem tab, int limit)
    {
        var r = tab.Result;
        tab.MappingSummary = "레코드 대조 조회 중…";
        tab.SourceView = null;
        tab.TargetView = null;
        try
        {
            var srcCols = await TableInspector.GetColumnsAsync(
                _opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr, r.Source);
            var tgtCols = await TableInspector.GetColumnsAsync(
                DbProviderKind.MsSql, DbConnectionMode.Direct, _opt.TargetConnStr, r.Target);

            if (srcCols.Count == 0 || tgtCols.Count == 0)
            {
                tab.MappingSummary = srcCols.Count == 0
                    ? $"소스 테이블 '{r.Source}' 스키마를 읽지 못했습니다 (연결 끊김 또는 접근 불가)."
                    : $"타겟 테이블 '{r.Target}' 스키마를 읽지 못했습니다.";
                return;
            }

            var maps = ColumnMapper.Build(srcCols, tgtCols, r.Source);
            var pairs = r.IdPairs.Take(limit).ToList();
            if (pairs.Count == 0 || string.IsNullOrEmpty(r.SourcePk))
                tab.MappingSummary =
                    "이번 실행에서 (소스 PK → 타겟 RECORD_ID) 짝이 기록된 행이 없어 대조할 레코드가 없습니다. " +
                    "(부모단위 스킵·링크 재사용 행은 타겟 RECORD_ID 를 몰라 짝을 기록하지 않습니다)";
            else
                await LoadPairsAsync(tab, srcCols, tgtCols, maps, pairs, limit);

            var tgtNow = await TableInspector.TryGetRowCountAsync(
                DbProviderKind.MsSql, DbConnectionMode.Direct, _opt.TargetConnStr, r.Target);
            tab.RefreshStats(tgtNow);
        }
        catch (Exception ex)
        {
            tab.MappingSummary = "레코드 대조 로드 실패: " + ex.Message;
        }
    }

    private async Task LoadPairsAsync(
        ResultTabItem tab, List<ColumnInfo> srcCols, List<ColumnInfo> tgtCols, List<ColumnMapping> maps,
        List<(long Src, long Tgt)> pairs, int limit)
    {
        var r = tab.Result;
        var crypto = await CryptoForAsync(r.Source);
        var srcIds = pairs.Select(p => p.Src).ToList();
        var tgtIds = pairs.Select(p => p.Tgt).ToList();

        var srcDt = await TableInspector.GetRowsByIdsAsync(
            _opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr,
            r.Source, srcCols, r.SourcePk, srcIds, crypto);
        var tgtDt = await TableInspector.GetRowsByIdsAsync(
            DbProviderKind.MsSql, DbConnectionMode.Direct, _opt.TargetConnStr,
            r.Target, OrderTargetCols(srcCols, tgtCols, maps), "RECORD_ID", tgtIds);

        var srcAligned = AlignByIds(srcDt, r.SourcePk, srcIds);
        var tgtAligned = AlignByIds(tgtDt, "RECORD_ID", tgtIds);

        tab.BuildColumnMaps(maps, srcAligned, tgtAligned);
        tab.SourceView = srcAligned.DefaultView;
        tab.TargetView = tgtAligned.DefaultView;

        int exact   = maps.Count(x => x.Status == MappingStatus.Exact);
        int rename  = maps.Count(x => x.Status == MappingStatus.Renamed);
        int srcOnly = maps.Count(x => x.Status == MappingStatus.SourceOnly);
        int tgtOnly = maps.Count(x => x.Status == MappingStatus.TargetOnly);
        tab.MappingSummary =
            $"컬럼 대응 — 일치 {exact} · 이름변경 {rename} · 소스에만 {srcOnly} · 타겟에만 {tgtOnly}" +
            $"   |   대조 {pairs.Count:N0}행 표시 (짝 확인 {r.IdPairs.Count:N0}건, 상한 {limit})" +
            (crypto != null ? "   |   암호화 컬럼은 복호값으로 전시" : "");
    }

    /// <summary>
    /// 그 소스 표에 복호화가 필요하고 가능하면 복호화 컨텍스트, 아니면 null.
    /// Probe 를 Task 로 캐시한다. 탭이 거의 동시에 로드돼도 두 번째 호출이 같은 Probe 를
    /// await 하므로, 완료 전 CanDecrypt=false 를 보고 암호화 컬럼을 숨기는 일이 없다.
    /// </summary>
    public async Task<CryptoContext?> CryptoForAsync(string sourceTable)
    {
        if (!_opt.UseDecryption) return null;
        if (!CryptoContext.RequiresDecryption(_opt.SourceKind, sourceTable)) return null;
        _cryptoProbeTask ??= ProbeCryptoAsync();
        await _cryptoProbeTask;
        return _crypto.CanDecrypt ? _crypto : null;
    }

    private async Task ProbeCryptoAsync()
    {
        _crypto.DecryptionEnabled = true;
        try { await _crypto.ProbeAsync(_opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr); }
        catch { /* 복호화는 부가 전시 — 실패해도 대조를 막지 않는다 */ }
    }

    /// <summary>타겟 컬럼을 대응하는 소스 컬럼 순서로 늘어놓고, 대응 없는 타겟 컬럼은 뒤에 붙인다.</summary>
    private static List<ColumnInfo> OrderTargetCols(
        IReadOnlyList<ColumnInfo> srcCols, IReadOnlyList<ColumnInfo> tgtCols, List<ColumnMapping> maps)
    {
        var srcToTgt = maps
            .Where(m => m.Status is MappingStatus.Exact or MappingStatus.Renamed)
            .GroupBy(m => m.SourceName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TargetName, StringComparer.OrdinalIgnoreCase);
        var tgtByName = tgtCols.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        var ordered = new List<ColumnInfo>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in srcCols)
            if (srcToTgt.TryGetValue(s.Name, out var tn)
                && tgtByName.TryGetValue(tn, out var tc) && used.Add(tc.Name))
                ordered.Add(tc);
        foreach (var t in tgtCols)
            if (used.Add(t.Name)) ordered.Add(t);
        return ordered;
    }

    /// <summary>행을 주어진 ID 순서로 다시 늘어놓는다. 없는 ID 는 빈 행(ID 만 채움)으로 자리를 지킨다.</summary>
    private static DataTable AlignByIds(DataTable dt, string idCol, IReadOnlyList<long> order)
    {
        var res = dt.Clone();
        // dt.Load 가 스키마의 NOT NULL 을 그대로 가져오므로, 빈 행을 넣을 수 있게 제약을 푼다.
        res.Constraints.Clear();
        foreach (DataColumn c in res.Columns)
        {
            c.AllowDBNull = true;
            c.AutoIncrement = false;
            c.ReadOnly = false;
        }

        var byId = new Dictionary<long, DataRow>();
        if (dt.Columns.Contains(idCol))
            foreach (DataRow row in dt.Rows)
                if (row[idCol] != DBNull.Value && long.TryParse(Convert.ToString(row[idCol]), out var id))
                    byId[id] = row;

        foreach (var id in order)
        {
            if (byId.TryGetValue(id, out var row))
            {
                res.ImportRow(row);
            }
            else
            {
                var blank = res.NewRow();
                if (res.Columns.Contains(idCol)) blank[idCol] = id;
                res.Rows.Add(blank);
            }
        }
        return res;
    }
}
