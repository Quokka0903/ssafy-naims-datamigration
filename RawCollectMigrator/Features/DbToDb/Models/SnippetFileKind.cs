namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// 테이블이 참조하는 외부 파일 종류.
/// 실제 파일은 CLASSIFICATIONDB 루트 아래 종류별 하위 폴더에 있다(2026-07-21 실측).
/// </summary>
public enum SnippetFileKind
{
    None,
    GramAndWav,   // .grm + .wav  → SNIPPET
    WavOnly,      // .wav 만       → SNIPPET
    Image,        // 함정 영상자료 → IMAGE
    CountryFlag   // 국기 이미지   → CTRYIMAGE
}
