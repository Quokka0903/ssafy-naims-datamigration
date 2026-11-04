namespace RawCollectMigrator.Features.DbToDb.Services.Spectrogram;

/// <summary>
/// WAV 원음에서 스펙트로그램을 만드는 생성기.
///
/// 구현 교체를 전제로 인터페이스로 분리했다. 현재는 외부 의존이 없는
/// <see cref="ManagedStftSpectrogramGenerator"/> 를 쓰고, 이후 실제 산출물(.dll)이
/// 확정되면 그 래퍼 구현으로 갈아끼운다(호출부 수정 없이).
/// </summary>
public interface ISpectrogramGenerator
{
    /// <summary>구현 이름(로그·보고서 표기용).</summary>
    string Name { get; }

    /// <summary>WAV 파일에서 스펙트로그램을 만든다. 프레임을 만들 수 없으면 FrameCount=0 으로 돌려준다.</summary>
    /// <param name="wavPath">원음 WAV 경로.</param>
    /// <param name="frameSize">FFT 프레임 크기(2의 거듭제곱). hop = frameSize/2.</param>
    SpectrogramResult Generate(string wavPath, int frameSize = 2048);
}
