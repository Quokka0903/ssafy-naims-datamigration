namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>
/// 수집원음의 NBlist.txt 한 줄(NUL 또는 공백 구분 토큰).
/// C++ 처럼 0번 = 종류, 3번 = 추출 크기(바이트), 7번 = 시작 프레임으로 읽는다.
/// </summary>
/// <param name="TypeText">종류 원문(협대역 · DIFAR · BT · AN · DICASS …).</param>
/// <param name="TypeCode">종류 코드(협대역 1, DIFAR 2, BT 3, AN 4, DICASS 8, 그 밖 0).</param>
/// <param name="StartFrame">시작 프레임.</param>
/// <param name="EndFrame">끝 프레임 = 시작 + 추출 크기 / 4 (C++ 와 같음).</param>
/// <param name="ExtractSizeBytes">추출 크기(바이트).</param>
/// <param name="Tokens">줄의 토큰 전부.</param>
public sealed record NbListRow(
    string TypeText, int TypeCode, int StartFrame, int EndFrame, int ExtractSizeBytes, IReadOnlyList<string> Tokens);
