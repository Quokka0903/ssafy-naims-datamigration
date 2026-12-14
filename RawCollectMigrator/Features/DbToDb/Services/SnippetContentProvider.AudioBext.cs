namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:bext보정] [NAIMS-ISSUE:WAV-BEXT] (사용자 승인 2026-12-14, NEEDS_DECISION D8)
// 스니펫 원음 blob 의 bext 를 NAIMS2 계약(UTC 기록 + TimeReference)대로 다시 쓴다. 규약·근거는 WavBextRewriter 머리말.
public sealed partial class SnippetContentProvider
{
    /// <summary>원음 bext 보정 단계 — 집계(<see cref="AudioBextStage.Summary"/>)는 호출부가 실행 끝에 로그로 남긴다.</summary>
    public AudioBextStage Bext { get; }

    /// <summary>이 행의 원음 blob — 원본 wav 의 bext 와 크기 필드만 고친 복사본. 원음이 없으면 빈 배열.</summary>
    private byte[] AudioBlobForRow(IReadOnlyDictionary<string, object?> row)
    {
        bool known = AudioBextStage.IsStartKnown(
            SnippetDate(row) != NoDate, _ndid, ToLong(row.GetValueOrDefault("A_START_TIME")),
            _gramStartMs, MsPerDayL, out int micros);
        return Bext.Apply(_audioRaw, _audioName, known ? SnippetStart(row) : null, micros);
    }
}
