using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Data.Common;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>같은 특징값은 후보 탐지에만 쓴다. 수용/중복 결정은 항상 사용자에게 받는다.</summary>
public static class FrameDuplicateReview
{
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool Missing(object? value) => value is null or DBNull;

    public static string SourceScope(string kind, string mode, string connection)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connection };
        var identity = builder.Keys.Cast<string>().Where(k => !k.Equals("pwd", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("password", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(k => new[] { k.ToUpperInvariant(), Convert.ToString(builder[k], CultureInfo.InvariantCulture) });
        return Hash(kind + "|" + mode + "|" + JsonSerializer.Serialize(identity));
    }

    public static List<FrameDuplicateCandidate> Find(IEnumerable<IReadOnlyDictionary<string, object?>> rows, string scope = "")
    {
        var source = rows.Select(row => new
        {
            Row = row,
            Id = Convert.ToInt64(row["FRAME_ID"]),
            Parent = Convert.ToInt64(row["TR_ID"]),
            Count = Convert.ToInt64(row["MFB_NO"]),
            Features = Enumerable.Range(1, 32).Select(i =>
                row.TryGetValue($"MFB_VALUE_{i}", out var value) && !Missing(value)
                    ? (float?)Convert.ToSingle(value) : null).ToArray(),
        }).ToArray();
        var result = new List<FrameDuplicateCandidate>();
        foreach (var group in source.GroupBy(r =>
                     $"{scope}|{r.Parent}|{r.Count}|{Hash(JsonSerializer.Serialize(r.Features))}"))
        {
            var members = group.OrderBy(r => r.Id).ToArray();
            if (members.Length < 2) continue;
            var fingerprint = Hash(scope + "|" + JsonSerializer.Serialize(members.Select(r =>
                r.Row.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(
                    p => p.Key.ToUpperInvariant(), p => SnapshotValue(p.Key, p.Value)))));
            foreach (var member in members)
            {
                var row = member.Row;
                result.Add(new FrameDuplicateCandidate(group.Key, fingerprint, member.Id, member.Parent,
                    row.GetValueOrDefault("DATE_SET_CHNG") is DateTime date ? date : null,
                    Missing(row.GetValueOrDefault("DET_COUNT")) ? null : Convert.ToInt64(row["DET_COUNT"]),
                    Convert.ToString(row.GetValueOrDefault("COMMENTS"))?.Trim() ?? "", member.Features, scope));
            }
        }
        return result;
    }

    private static string? SnapshotValue(string column, object? value) => value switch
    {
        null or DBNull => null,
        DateTime time => "t:" + time.Ticks.ToString(CultureInfo.InvariantCulture),
        string text => "s:" + LegacyText.Normalize(text),
        _ when column.StartsWith("MFB_VALUE_", StringComparison.OrdinalIgnoreCase)
            => "n:" + Convert.ToDouble(value).ToString("R", CultureInfo.InvariantCulture),
        _ => "n:" + Convert.ToDecimal(value).ToString("G29", CultureInfo.InvariantCulture),
    };

    public static List<Dictionary<string, object?>> ReadSnapshot(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var data = root.ValueKind == JsonValueKind.Object ? root.GetProperty("rows") : root;
        return data.EnumerateArray().Select(item => item.EnumerateObject().ToDictionary(
            p => p.Name.ToUpperInvariant(), p => p.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.Number when p.Name.StartsWith("MFB_VALUE_", StringComparison.OrdinalIgnoreCase) => (object)p.Value.GetDouble(),
                JsonValueKind.Number => p.Value.GetDecimal(),
                JsonValueKind.String when p.Name.Equals("DATE_SET_CHNG", StringComparison.OrdinalIgnoreCase) => p.Value.GetDateTime(),
                JsonValueKind.String => p.Value.GetString(),
                _ => throw new FormatException("원본 프레임 스냅숏 값 형식이 올바르지 않습니다."),
            }, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public static string ReadScope(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("scope", out var value) ? value.GetString() ?? "" : "";
    }

    internal static long? CanonicalTarget(FrameDuplicateDecision choice, IdRemapper ids) =>
        choice.Action == FrameDuplicateDecision.Duplicate && choice.CanonicalSourcePk is { } source
        && ids.TryGet("TR_FRAME", source, out var target) ? target : null;

    public static int PendingCount(IReadOnlyList<FrameDuplicateCandidate> candidates,
        IReadOnlyDictionary<string, FrameDuplicateDecision> decisions) =>
        candidates.Count(c => DecisionFor(c, candidates, decisions) == null);

    public static void RequireDecisions(RunMode mode, IReadOnlyList<FrameDuplicateCandidate> candidates,
        IReadOnlyDictionary<string, FrameDuplicateDecision> decisions)
    {
        int pending = PendingCount(candidates, decisions);
        if (mode == RunMode.Commit && pending > 0)
            throw new InvalidOperationException($"프레임 중복 후보 {pending}행이 미결입니다. 리허설 검토의 [프레임 중복 후보]에서 선택한 뒤 다시 실행하세요.");
    }

    public static FrameDuplicateDecision? DecisionFor(
        FrameDuplicateCandidate candidate, IReadOnlyList<FrameDuplicateCandidate> all,
        IReadOnlyDictionary<string, FrameDuplicateDecision> decisions)
    {
        if (!decisions.TryGetValue(candidate.Key, out var decision)
            || !string.Equals(decision.Fingerprint, candidate.Fingerprint, StringComparison.Ordinal)) return null;
        if (decision.Action == FrameDuplicateDecision.Separate)
            return decision.CanonicalSourcePk == null ? decision : null;
        if (decision.Action != FrameDuplicateDecision.Duplicate || decision.CanonicalSourcePk == candidate.SourcePk)
            return null;
        var roots = all.Where(c => c.GroupKey == candidate.GroupKey && c.SourcePk == decision.CanonicalSourcePk).Take(2).ToArray();
        if (roots.Length != 1 || !decisions.TryGetValue(roots[0].Key, out var root)
            || root.Action != FrameDuplicateDecision.Separate || root.CanonicalSourcePk != null
            || root.Fingerprint != candidate.Fingerprint) return null;
        return decision;
    }
}
