using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.Startup.Services;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.Startup.ViewModels;

/// <summary>시작 화면의 접속 쪽: 최근 접속 · 연결 확인 · 접속 문자열 변환 · 연결 탐색.</summary>
public sealed partial class StartupViewModel
{
    // ══════════ [찾기:접속기억] 최근 접속 ══════════
    // 한 번 붙어 본 대상은 ConnectionVault 가 기억한다. 여기서는 그 목록을 보여 주고,
    // 고르면 <비밀번호까지 완성된> 문자열을 그대로 넣은 뒤 곧바로 연결을 확인한다.
    // 현장에서 접속문자열을 손으로 다시 짜는 일 자체를 없애는 것이 목적이다.

    public IReadOnlyList<ConnectionProfile> TargetRecents
    {
        get => _targetRecents;
        private set => SetProperty(ref _targetRecents, value);
    }

    public IReadOnlyList<ConnectionProfile> SourceRecents
    {
        get => _sourceRecents;
        private set => SetProperty(ref _sourceRecents, value);
    }

    /// <summary>최근 목록에서 고른 타겟. 사용자가 고르면 그대로 넣고 곧바로 확인한다.</summary>
    public ConnectionProfile? SelectedTargetRecent
    {
        get => _selectedTargetRecent;
        set
        {
            if (!SetProperty(ref _selectedTargetRecent, value) || value == null) return;
            PutTargetConn(value.ConnStr);
            S.TargetConn = value.ConnStr;
            _ = VerifyTargetAsync();
        }
    }

    /// <summary>최근 목록에서 고른 소스. 사용자가 고르면 종류·접속방식까지 함께 되살리고 확인한다.</summary>
    public ConnectionProfile? SelectedSourceRecent
    {
        get => _selectedSourceRecent;
        set
        {
            if (!SetProperty(ref _selectedSourceRecent, value) || value == null) return;
            S.SourceKind = value.Kind;
            S.SourceMode = value.Mode;
            RaiseSourceShape();
            PutSourceConn(value.ConnStr);
            S.SourceConn = value.ConnStr;
            _ = VerifySourceAsync();
        }
    }

    /// <summary>최근 접속 목록을 다시 채우고, 지금 쓰는 대상을 골라 둔다(확인은 다시 돌리지 않는다).</summary>
    private void RefreshRecents()
    {
        TargetRecents = ConnectionVault.Recent(ConnectionRole.Target);
        SourceRecents = ConnectionVault.Recent(ConnectionRole.Source);

        Put(ref _selectedTargetRecent, Match(TargetRecents, TargetKey()), nameof(SelectedTargetRecent));
        Put(ref _selectedSourceRecent, Match(SourceRecents, SourceKey()), nameof(SelectedSourceRecent));
    }

    private static string TargetKey() =>
        ConnectionVault.KeyOf(ConnectionRole.Target, DbProviderKind.MsSql, DbConnectionMode.Direct, S.TargetConn);

    private static string SourceKey() =>
        ConnectionVault.KeyOf(ConnectionRole.Source, S.SourceKind, S.SourceMode, S.SourceConn);

    /// <summary>목록에서 같은 대상을 찾는다(없으면 null → 선택 없음).</summary>
    private static ConnectionProfile? Match(IEnumerable<ConnectionProfile> list, string key) =>
        list.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>고른 항목(없으면 지금 쓰는 대상)을 기억에서 지운다.</summary>
    private void ForgetTarget() => Forget(SelectedTargetRecent, TargetKey());

    private void ForgetSource() => Forget(SelectedSourceRecent, SourceKey());

    private void Forget(ConnectionProfile? picked, string fallbackKey)
    {
        ConnectionVault.Forget(picked?.Key ?? fallbackKey);
        RefreshRecents();
    }

    // ── 소스 종류 · 접속 문자열 변환 ───────────────────────────

    private void ChangeSourceKind(DbProviderKind kind)
    {
        if (S.SourceKind == kind) return;
        S.SourceKind = kind;
        RaiseSourceShape();
        SwapTemplateIfUntouched();
        Refresh();
    }

    /// <summary>현재 접속문자열이 알려진 기본 템플릿 4종 중 하나면 새 종류·방식 템플릿으로 교체한다.</summary>
    private void SwapTemplateIfUntouched()
    {
        var cur = SourceConn.Trim();
        bool untouched =
            cur.Length == 0 ||
            (from k in new[] { DbProviderKind.Oracle, DbProviderKind.MsSql }
             from m in new[] { DbConnectionMode.Odbc, DbConnectionMode.Direct }
             select DbProvider.DefaultSourceFor(k, m)).Any(t => string.Equals(t.Trim(), cur, StringComparison.OrdinalIgnoreCase));

        if (!untouched) return;
        // 템플릿을 갈아끼울 때도 기억해 둔 비밀번호를 바로 채워 넣는다.
        var next = ConnectionVault.Complete(ConnectionRole.Source, S.SourceKind, S.SourceMode,
                                            DbProvider.DefaultSourceFor(S.SourceKind, S.SourceMode));
        PutSourceConn(next);
        S.SourceConn = next;
    }

    private void ResetSource()
    {
        var next = ConnectionVault.Complete(ConnectionRole.Source, S.SourceKind, S.SourceMode,
                                            DbProvider.DefaultSourceFor(S.SourceKind, S.SourceMode));
        PutSourceConn(next);
        S.SourceConn = next;
        Refresh();
    }

    // [찾기:DSN없이접속]
    /// <summary>
    /// DSN 형식 접속문자열을 드라이버 직접 지정(DSN-less)으로 바꾼다.
    /// DSN 이 이 프로세스에서 안 보일 때(IM002) 곧바로 우회할 수 있는 경로다.
    /// </summary>
    private void DsnLess()
    {
        var cur = SourceConn.Trim();
        var converted = OdbcCatalog.ToDsnLess(cur);
        if (converted == cur)
        {
            _dialogs.ShowWarning("변환할 DSN 을 찾지 못했습니다.\n\n" + OdbcCatalog.DiagnoseDsn(cur), "DSN 없이 접속");
            return;
        }
        PutSourceConn(converted);
        S.SourceConn = converted;
        SourceStatus = "DSN 없이 붙도록 바꿨습니다 — [연결 확인]을 눌러 확인하세요.";
        Refresh();
    }

    // [찾기:다이렉트전환]
    /// <summary>
    /// ODBC 접속문자열을 Oracle 다이렉트(관리형 드라이버)로 바꾸고 접속 방식도 함께 전환한다.
    /// DSN 등록·드라이버 비트수·프로세스 권한 의존을 통째로 없애는 경로다.
    /// </summary>
    private void ToDirect()
    {
        if (S.SourceKind != DbProviderKind.Oracle)
        {
            _dialogs.ShowWarning("다이렉트 전환은 Oracle 소스에만 적용됩니다.", "다이렉트로 전환");
            return;
        }

        var converted = OdbcCatalog.ToOracleDirect(SourceConn.Trim());
        if (converted.Length == 0)
        {
            _dialogs.ShowWarning(
                "접속 대상(host:port/service)을 알아내지 못했습니다.\n\n" +
                "DSN 에 DBQ 가 없거나 DSN 자체가 보이지 않습니다. 아래 형식으로 직접 입력하세요:\n" +
                "  User Id=LEGACYNAIMS;Password=…;Data Source=localhost:1522/LegacyNaims;",
                "다이렉트로 전환");
            return;
        }

        S.SourceMode = DbConnectionMode.Direct;
        RaiseSourceShape();
        PutSourceConn(converted);
        S.SourceConn = converted;
        SourceStatus = "다이렉트(관리형 드라이버)로 바꿨습니다 — [연결 확인]을 눌러 확인하세요. " +
                       "DSN·Oracle 클라이언트 설치가 필요 없습니다.";
        Refresh();
    }

    // ── 연결 확인 ──────────────────────────────────────────────

    /// <summary>타겟(NAIMS2)에 실제로 접속해 버전을 읽어 확인한다. 성공해야 [작업 시작]이 열린다.</summary>
    private async Task VerifyTargetAsync()
    {
        // [찾기:접속완성] 비밀번호가 비어 있으면 기억해 둔 값으로 채운 뒤 시도한다.
        var conn = ConnectionVault.Complete(ConnectionRole.Target, DbProviderKind.MsSql,
                                            DbConnectionMode.Direct, TargetConn.Trim());
        if (conn != TargetConn.Trim()) PutTargetConn(conn);
        S.TargetConn = conn;

        TargetStatus = "확인 중…";
        var (ok, msg) = await ConnectionTester.TestAsync(DbProviderKind.MsSql, DbConnectionMode.Direct, S.TargetConn);
        S.TargetVerified = ok;
        S.TargetInfo = msg;
        TargetStatus = (ok ? "✅ " : "❌ ") + msg;

        // [찾기:접속기억] 성공한 것만 기억한다 — 실패한 문자열을 남기면 같은 실패를 되풀이한다.
        if (ok)
        {
            ConnectionVault.Remember(ConnectionRole.Target, DbProviderKind.MsSql,
                                     DbConnectionMode.Direct, S.TargetConn);
            RefreshRecents();
        }
        Refresh();
    }

    /// <summary>소스(구 NAIMS)에 접속해 확인한다. 실패해도 파일 이관은 진행할 수 있다.</summary>
    private async Task VerifySourceAsync()
    {
        // [찾기:접속완성] 타겟과 같은 규칙 — 기억해 둔 비밀번호로 채운 뒤 시도한다.
        var filled = ConnectionVault.Complete(ConnectionRole.Source, S.SourceKind, S.SourceMode,
                                              SourceConn.Trim());
        if (filled != SourceConn.Trim()) PutSourceConn(filled);
        S.SourceConn = filled;
        SourceStatus = "확인 중…";

        // [찾기:DSN자동폴백] IM002 면 DSN 없이 한 번 더 시도하고, 성공하면 그 문자열을 채택한다.
        var (ok, msg, working) = await ConnectionTester.TestWithFallbackAsync(S.SourceKind, S.SourceMode, S.SourceConn);
        if (ok && working != S.SourceConn)
        {
            PutSourceConn(working);
            S.SourceConn = working;
        }

        S.SourceVerified = ok;
        S.SourceInfo = msg;
        SourceStatus = (ok ? "✅ " : "❌ ") + msg
            + (ok ? "" : "   (파일 이관만 할 경우 이 항목은 없어도 됩니다)");

        // [찾기:접속기억] 폴백으로 문자열이 바뀌었으면 실제로 붙은 그 값을 기억한다.
        if (ok)
        {
            ConnectionVault.Remember(ConnectionRole.Source, S.SourceKind, S.SourceMode, S.SourceConn);
            RefreshRecents();
        }
        Refresh();
    }

    /// <summary>연결 탐색 창을 열어 고른 항목을 타겟/소스에 반영한다.</summary>
    private void Discover()
    {
        if (_discover() is not { } picked) return;

        if (picked.Source is { } src)
        {
            S.SourceKind = src.Kind;
            S.SourceMode = src.Mode;
            // 탐색이 찾아 준 대상도 전에 붙어 봤다면 비밀번호를 채워 준다.
            S.SourceConn = ConnectionVault.Complete(ConnectionRole.Source, src.Kind, src.Mode, src.ConnStr);
        }
        if (!string.IsNullOrEmpty(picked.Target))
            S.TargetConn = ConnectionVault.Complete(ConnectionRole.Target, DbProviderKind.MsSql,
                                                    DbConnectionMode.Direct, picked.Target);

        LoadFromSession();
    }
}
