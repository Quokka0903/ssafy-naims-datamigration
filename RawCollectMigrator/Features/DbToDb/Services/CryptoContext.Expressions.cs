using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>복호화 SQL 식 만들기와 규칙 설명 · 값 해석.</summary>
public sealed partial class CryptoContext
{
    // ─────────────────────────────────────────────────────────────
    //  3) SELECT 식 생성
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// SELECT 목록에 넣을 컬럼 식을 만든다.
    /// 암호화 컬럼이고 키가 있으면 복호화 식으로, 아니면 원본 컬럼 그대로 반환한다.
    /// 레거시 FN_Decryption 이 RTRIM 을 걸었으므로 동일하게 맞춘다.
    /// </summary>
    public string SelectExpression(DbProviderKind kind, string table, ColumnInfo col)
    {
        var quoted = DbProvider.QuoteColumn(kind, col.Name);
        // [찾기:복호토글] 복호화 비활성이면 암호화 컬럼이라도 원문 그대로(복호식으로 감싸지 않음).
        if (!DecryptionEnabled || !IsEncrypted(kind, table, col.Name))
            return quoted;

        if (kind == DbProviderKind.Oracle)
        {
            // 발견된 복호화 식({col} 치환)으로 감싼다. 없으면 원본 RAW → 상위(TryResolve)에서 차단.
            if (Mode == DecryptMode.SymmetricKey && !string.IsNullOrWhiteSpace(OracleDecryptTemplate))
                return OracleDecryptTemplate!.Replace("{col}", quoted) + " AS " + quoted;
            return quoted;
        }

        var spec = EncryptedColumns.First(c =>
            string.Equals(c.Table, table, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.Column, col.Name, StringComparison.OrdinalIgnoreCase));

        return Mode == DecryptMode.SymmetricKey
            ? $"RTRIM(CONVERT(varchar({Math.Max(spec.TargetMaxLength, 50)}), DECRYPTBYKEY({quoted}))) AS {quoted}"
            : quoted;   // 값 대체는 ResolveValue 에서 처리
    }

    /// <summary>
    /// 복호화 식만(별칭 없이) 반환한다. 미리보기 전/후 전시에서 별칭을 따로 붙일 때 쓴다.
    /// 복호화 수단이 없으면 원본 컬럼을 그대로 돌려준다.
    /// </summary>
    public string DecryptExpressionOnly(DbProviderKind kind, string table, ColumnInfo col)
    {
        var quoted = DbProvider.QuoteColumn(kind, col.Name);
        // [찾기:복호토글] 복호화 비활성이면 원문 그대로.
        if (!DecryptionEnabled || !IsEncrypted(kind, table, col.Name)) return quoted;

        if (kind == DbProviderKind.Oracle)
            return Mode == DecryptMode.SymmetricKey && !string.IsNullOrWhiteSpace(OracleDecryptTemplate)
                ? OracleDecryptTemplate!.Replace("{col}", quoted)
                : quoted;

        var spec = EncryptedColumns.First(c =>
            string.Equals(c.Table, table, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.Column, col.Name, StringComparison.OrdinalIgnoreCase));
        return Mode == DecryptMode.SymmetricKey
            ? $"RTRIM(CONVERT(varchar({Math.Max(spec.TargetMaxLength, 50)}), DECRYPTBYKEY({quoted})))"
            : quoted;
    }

    /// <summary>
    /// 암호화 컬럼의 "복호화 전" 원문(암호문/RAW)을 앞 32바이트 헥스로 보여 주는 식.
    /// 미리보기 전/후 전시의 '전' 열에 쓴다.
    /// </summary>
    public static string RawPreviewExpression(DbProviderKind kind, string col)
    {
        var quoted = DbProvider.QuoteColumn(kind, col);
        // 앞 64 헥스문자(=32바이트)만. RAW 전체를 헥스로 바꾼 뒤 문자열로 자르므로
        // 실제 길이보다 크게 요청해 ORA-06502 나는 일이 없다.
        return kind == DbProviderKind.Oracle
            ? $"SUBSTR(RAWTOHEX({quoted}), 1, 64)"
            : $"CONVERT(varchar(max), SUBSTRING({quoted}, 1, 32), 2)";
    }

    /// <summary>현재 적용 중인 복호화 규칙을 사람이 읽을 수 있게 설명한다(UI 전시용).</summary>
    public string RuleDescription()
    {
        if (SourceKind == DbProviderKind.Oracle)
        {
            if (string.IsNullOrWhiteSpace(OracleDecryptTemplate))
                return "규칙 미발견 — [🔐 Oracle 암호화 추출]을 먼저 실행하세요.";
            bool plain = OracleDecryptTemplate!.StartsWith("UTL_I18N.RAW_TO_CHAR({col}", StringComparison.Ordinal)
                      || OracleDecryptTemplate == "UTL_RAW.CAST_TO_VARCHAR2({col})";
            return $"{OracleDecryptTemplate}"
                 + (plain ? "   (암호화 아님 · RAW→문자 디코드)" : "   (복호화 함수)");
        }

        return Mode == DecryptMode.SymmetricKey
            ? $"RTRIM(CONVERT(varchar, DECRYPTBYKEY(col)))   [대칭키 {SymmetricKeyName} · 인증서 {CertificateName}]"
            : $"대칭키 미개방 — {Diagnosis}";
    }

    /// <summary>
    /// 읽어온 값을 타겟에 넣을 최종 평문으로 변환한다.
    /// SymmetricKey 모드면 이미 평문이므로 그대로, 아니면 대체값을 만든다.
    /// </summary>
    public object? ResolveValue(string table, string column, object? raw, long sourcePk)
    {
        if (!IsEncrypted(table, column)) return raw;

        switch (Mode)
        {
            case DecryptMode.SymmetricKey:
                // [NAIMS-ISSUE:CHAR-PADDING] 복호 결과도 소스 char(N) 폭만큼 공백이 붙어 온다.
                //   정규화 규칙은 LegacyText 한 곳에만 둔다(여기서 따로 TrimEnd 하지 않는다).
                return LegacyText.NormalizeValue(raw);

            case DecryptMode.ExternalMap:
                if (_externalMap.TryGetValue($"{table}.{column}", out var m)
                    && m.TryGetValue(sourcePk, out var name))
                    return LegacyText.Normalize(name);
                return $"UNKNOWN_{sourcePk}";

            case DecryptMode.Placeholder:
                return $"UNKNOWN_{sourcePk}";

            default:
                throw new InvalidOperationException(
                    $"{table}.{column} 은 암호화 컬럼이다. 복호화 수단이 없어 이관할 수 없다. ({Diagnosis})");
        }
    }
}
