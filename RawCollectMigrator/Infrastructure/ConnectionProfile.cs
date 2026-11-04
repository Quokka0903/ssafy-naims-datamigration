using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;

namespace RawCollectMigrator.Infrastructure;

/// <summary>기억해 둔 접속 한 벌.</summary>
public sealed class ConnectionProfile
{
    public ConnectionRole Role { get; init; }
    public DbProviderKind Kind { get; init; } = DbProviderKind.MsSql;
    public DbConnectionMode Mode { get; init; } = DbConnectionMode.Direct;

    /// <summary>완성된 접속문자열(비밀번호 포함 — 화면에 그대로 넣으면 붙는다).</summary>
    public string ConnStr { get; set; } = "";

    /// <summary>사람이 읽는 이름. 없으면 서버·계정만 보인다.</summary>
    public string Label { get; init; } = "";

    public DateTime LastUsed { get; set; }

    /// <summary>소스에 박아 둔 기본 항목인지(파일에 저장하지 않는다).</summary>
    public bool Seeded { get; init; }

    public string Key => ConnectionVault.KeyOf(Role, Kind, Mode, ConnStr);

    /// <summary>드롭다운에 보이는 한 줄.</summary>
    public string Display
    {
        get
        {
            var user = AppSession.UserOf(ConnStr);
            var who = user.Length > 0 ? user : "통합 인증";
            var head = Label.Length > 0 ? Label + " — " : "";
            var how = Role == ConnectionRole.Source
                ? $" [{DbProvider.DisplayName(Kind)}·{DbProvider.ModeName(Mode)}]"
                : "";
            var pw = SecretStore.NeedsPassword(ConnStr) ? "  🔑없음" : "";
            var mark = Seeded ? "  (기본)" : "";
            return $"{head}{AppSession.ServerOf(ConnStr)} · {who}{how}{mark}{pw}";
        }
    }

    public override string ToString() => Display;
}
