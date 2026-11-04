namespace RawCollectMigrator.Features.DbToDb.Services.Spectrogram;

// [찾기:스펙트로그램] AI/TR 스니펫 스펙트로그램 생성 지점
/// <summary>
/// 스펙트로그램 한 건의 산출 결과.
/// 데이터 배치는 NAIMS-II S0 규약을 따른다 — <b>frame-major 평탄 float 배열</b>로
/// <c>value[frame * BinCount + bin]</c> 순서다(진폭 magnitude, dB 변환 없음).
/// </summary>
/// <param name="Amplitude">frame-major 평탄 진폭 배열.</param>
/// <param name="BinCount">프레임당 주파수 빈 수(S0 규약 801).</param>
/// <param name="FrameCount">프레임 수.</param>
/// <param name="StartFreq">첫 빈의 주파수(Hz).</param>
/// <param name="EndFreq">마지막 빈의 주파수(Hz).</param>
/// <param name="FramePerSec">초당 프레임 수(= 샘플레이트 / hop).</param>
public sealed record SpectrogramResult(
    float[] Amplitude, int BinCount, int FrameCount,
    float StartFreq, float EndFreq, float FramePerSec)
{
    public bool IsEmpty => FrameCount <= 0 || Amplitude.Length == 0;

    /// <summary>DB varbinary 컬럼에 넣을 바이트 배열(float 리틀엔디안 그대로).</summary>
    public byte[] ToBytes()
    {
        var b = new byte[(long)Amplitude.Length * sizeof(float)];
        System.Buffer.BlockCopy(Amplitude, 0, b, 0, b.Length);
        return b;
    }
}
