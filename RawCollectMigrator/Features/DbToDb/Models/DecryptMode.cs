namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// 암호화 컬럼을 어떤 방식으로 평문화할지.
/// </summary>
public enum DecryptMode
{
    /// <summary>아직 판정 전.</summary>
    Unknown,

    /// <summary>
    /// 소스 DB에 대칭키가 살아 있어 DECRYPTBYKEY 로 직접 복호화.
    /// ★ 정상 경로. 키 확보 시 자동으로 이 모드가 선택된다.
    /// </summary>
    SymmetricKey,

    /// <summary>
    /// 키가 없어 외부에서 받은 "소스PK,평문이름" CSV 로 대체.
    /// 레거시 클라이언트 화면에서 뽑아낸 목록을 주입하는 우회 경로.
    /// </summary>
    ExternalMap,

    /// <summary>
    /// 키도 CSV도 없을 때 'UNKNOWN_&lt;소스ID&gt;' 로 채워 구조만 이관.
    /// 사람이 읽을 수 없으므로 최후 수단.
    /// </summary>
    Placeholder,

    /// <summary>복호화 불가 — 해당 테이블 이관을 중단한다.</summary>
    Blocked
}
