using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:트리정렬]
/// <summary>
/// 결과 표를 <b>테이블 트리 순</b>으로 늘어놓는다 — CLASSES → VESSEL_DATA → CHARACTERISTICS … 처럼
/// 부모 바로 뒤에 그 자식이 온다. 실행 순서(위상 정렬)는 "넣을 수 있는 순서" 라 사람이 훑기엔 흩어져 보인다.
/// 사람은 자료를 계통으로 기억하므로, 찾는 순서와 늘어놓는 순서가 같아야 한다.
/// </summary>
public static class TableTreeOrder
{
    public static List<TableResult> OrderByTree(IReadOnlyList<TableResult> tables)
    {
        var plans = MigrationPlan.Defaults();
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < plans.Count; i++) rank[plans[i].SourceTable] = i;

        var byName = new Dictionary<string, TableResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables) byName[t.Source] = t;

        var (roots, childrenOf) = BuildForest(plans, byName);

        var outp = new List<TableResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(TablePlan p)
        {
            if (!seen.Add(p.SourceTable)) return;      // 순환·중복 방어
            if (byName.TryGetValue(p.SourceTable, out var t)) outp.Add(t);
            if (!childrenOf.TryGetValue(p.SourceTable, out var kids)) return;
            foreach (var k in kids.OrderBy(k => rank.GetValueOrDefault(k.SourceTable, int.MaxValue)))
                Walk(k);
        }
        foreach (var r in roots.OrderBy(r => rank.GetValueOrDefault(r.SourceTable, int.MaxValue)))
            Walk(r);

        foreach (var t in tables)          // 계획 밖의 표도 빠뜨리지 않는다
            if (seen.Add(t.Source)) outp.Add(t);
        return outp;
    }

    /// <summary>
    /// 부모 → 자식들. 부모는 첫 번째 FK 로 정한다(다중 FK 표는 한 계통에만 매단다 —
    /// 같은 표가 두 번 나오면 그게 더 헷갈린다).
    /// </summary>
    private static (List<TablePlan> Roots, Dictionary<string, List<TablePlan>> ChildrenOf) BuildForest(
        List<TablePlan> plans, Dictionary<string, TableResult> byName)
    {
        var childrenOf = new Dictionary<string, List<TablePlan>>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<TablePlan>();
        foreach (var p in plans)
        {
            if (!byName.ContainsKey(p.SourceTable)) continue;
            var parent = p.ForeignKeys
                .Select(f => f.ParentSourceTable)
                .FirstOrDefault(n => byName.ContainsKey(n)
                                     && !n.Equals(p.SourceTable, StringComparison.OrdinalIgnoreCase));
            if (parent == null) { roots.Add(p); continue; }
            if (!childrenOf.TryGetValue(parent, out var list))
                childrenOf[parent] = list = new List<TablePlan>();
            list.Add(p);
        }
        return (roots, childrenOf);
    }
}
