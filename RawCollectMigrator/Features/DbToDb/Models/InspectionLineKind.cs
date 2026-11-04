namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>분석 결과 한 줄의 모양.</summary>
public enum InspectionLineKind
{
    /// <summary>구역 제목.</summary>
    Section,
    /// <summary>안내 · 성공 · 오류 한 줄(색 지정).</summary>
    Message,
    /// <summary>키 : 값.</summary>
    KeyValue,
    /// <summary>고정폭 글꼴 덩어리(헥스 덤프).</summary>
    Mono,
}
