namespace RawCollectMigrator.Features.DbToDb.Models;

public enum LegacyGrmKind
{
    Unknown,
    NbSnippet,   // nb_*.grm — 128B 헤더 + BYTE 본문
    AiSnippet,   // ai_*.grm — 216B 헤더 + BYTE 본문
    RawFloat,    // 헤더 없는 순수 float[] (정밀분석 스니펫)
    R8           // 이미 신규 66B 포맷
}
