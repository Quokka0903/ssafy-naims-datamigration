namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>이 PC에 설치된 Oracle 인스턴스 한 건(서비스 등록 기준).</summary>
/// <param name="Sid">인스턴스 SID(서비스명 OracleService&lt;SID&gt; 에서 추출).</param>
/// <param name="StartType">서비스 시작 유형(자동/수동/사용 안 함).</param>
/// <param name="InstanceRunning">oracle.exe 가 돌고 있는지.</param>
/// <param name="ListenerRunning">tnslsnr.exe 가 돌고 있는지.</param>
/// <param name="ServiceName">Windows 서비스 이름(시작 안내에 쓴다).</param>
public sealed record LocalOracleInstance(
    string Sid, string StartType, bool InstanceRunning, bool ListenerRunning, string ServiceName)
{
    /// <summary>지금 접속을 시도할 수 있는 상태인지(인스턴스·리스너 모두 구동 중).</summary>
    public bool Up => InstanceRunning && ListenerRunning;

    /// <summary>사람이 읽는 상태 설명.</summary>
    public string StateText => Up
        ? "구동 중"
        : (!InstanceRunning && !ListenerRunning ? "인스턴스·리스너 정지"
           : (!InstanceRunning ? "인스턴스 정지" : "리스너 정지"));
}
