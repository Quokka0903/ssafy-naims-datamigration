namespace RawCollectMigrator.Features.DbToDb.Models;

// [NAIMS-ISSUE:CONN-MODE] 소스 접속 방식 — ODBC(폐쇄망 기본) vs 다이렉트(관리형 라이브러리)
/// <summary>
/// 소스 DB 접속 방식. 폐쇄망 현행은 ODBC(윈도우 ODBC 드라이버 관리자 경유)이고,
/// 다이렉트는 벤더 관리형 드라이버(OracleConnection / SqlConnection)로 직접 붙는다.
/// 방언(식별자 인용·TOP/ROWNUM·카탈로그 뷰)은 <see cref="DbProviderKind"/> 로만 갈리고,
/// 접속 방식은 여기서 (a) 어떤 연결 객체를 만드느냐 (b) 파라미터 표기(? vs :/@) 두 가지만 바꾼다.
/// </summary>
public enum DbConnectionMode
{
    /// <summary>Windows ODBC 드라이버 관리자 경유(DSN 또는 DSN-less). 폐쇄망 기본값.</summary>
    Odbc,
    /// <summary>벤더 관리형 드라이버로 직접 접속(OracleConnection / SqlConnection).</summary>
    Direct
}
