using System.Globalization;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 이미 재사용으로 판정된 행의 ID 복구용이다. 저장값이 소스와 타겟 양쪽에서
/// 각각 한 행에만 해당할 때만 연결한다. INSERT 여부나 자연키 판정을 대신하지 않는다.
/// </summary>
internal static class ReusedRowMatcher
{
    internal sealed record Row(long Id, IReadOnlyList<object?> Values);

    internal static Dictionary<long, long> Match(
        IReadOnlyList<TargetColumn> columns, IEnumerable<Row> source, IEnumerable<Row> target)
    {
        if (columns.Count == 0) return new();
        var left = UniqueValues(columns, source);
        var right = UniqueValues(columns, target);
        var result = new Dictionary<long, long>();
        foreach (var (key, sourceId) in left)
            if (right.TryGetValue(key, out var targetId) && targetId > 0)
                result.Add(sourceId, targetId);
        return result;
    }

    private static Dictionary<string, long> UniqueValues(
        IReadOnlyList<TargetColumn> columns, IEnumerable<Row> rows)
    {
        var all = rows.ToArray();
        var duplicateIds = all.GroupBy(r => r.Id).Where(g => g.Count() != 1).Select(g => g.Key).ToHashSet();
        var index = new Dictionary<string, (long Id, int Count)>(StringComparer.Ordinal);
        foreach (var row in all)
        {
            if (duplicateIds.Contains(row.Id) || row.Values.Count != columns.Count) continue;
            var key = Key(columns, row.Values);
            if (key == null) continue;
            index[key] = index.TryGetValue(key, out var previous)
                ? (previous.Id, previous.Count + 1) : (row.Id, 1);
        }
        return index.Where(p => p.Value.Count == 1)
            .ToDictionary(p => p.Key, p => p.Value.Id, StringComparer.Ordinal);
    }

    private static string? Key(IReadOnlyList<TargetColumn> columns, IReadOnlyList<object?> values)
    {
        try
        {
            var normalized = new object?[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                var value = ScalarConverter.ConvertScalar(values[i], columns[i]);
                normalized[i] = value switch
                {
                    null or DBNull => null,
                    DateTime time => time.Ticks.ToString(CultureInfo.InvariantCulture),
                    byte[] bytes => Convert.ToBase64String(bytes),
                    _ => value,
                };
            }
            return JsonSerializer.Serialize(normalized);
        }
        catch (RowSkip) { return null; }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}
