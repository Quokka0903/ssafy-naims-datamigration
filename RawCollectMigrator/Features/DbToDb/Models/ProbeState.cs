namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>엔드포인트 판정 상태. 아래로 갈수록 확신이 강하다.</summary>
public enum ProbeState
{
    /// <summary>아직 확인하지 않음(카탈로그에서 이름만 읽은 상태).</summary>
    Unknown,
    /// <summary>TCP 연결 자체가 안 됨.</summary>
    Unreachable,
    /// <summary>설치돼 있으나 서비스가 정지 중 — 켜기만 하면 된다. [찾기:로컬오라클]</summary>
    ServiceStopped,
    /// <summary>포트는 열려 있으나 DB 프로토콜 확인 전.</summary>
    PortOpen,
    /// <summary>프로토콜 응답 확인 — DB 서버가 확실히 있다.</summary>
    Reachable,
    /// <summary>서버 실재 확정. 자격증명만 맞으면 붙는다.</summary>
    AuthRequired,
    /// <summary>로그인은 되나 지정한 DB/서비스가 없다.</summary>
    WrongDatabase,
    /// <summary>계정 잠김 — 더 시도하면 안 된다.</summary>
    Locked,
    /// <summary>실제 접속 성공.</summary>
    Connected,
}
