using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// R8 66B 그램 태그 회귀 시험.
///
/// 왜 시험으로 못 박는가 — 태그가 틀려도 <b>아무도 오류를 내지 않는다.</b>
/// 전시 측 ArGramCodec.TryDeserialize 는 선두 2B 가 "A0" 가 아니면 곧바로
/// legacy AIGramSnippetHeader(213B) 경로로 넘어가 blob 을 "거부하지 않고 잘못 읽는다".
/// 즉 이관은 성공으로 끝나고, 몇 달 뒤 화면에서 엉뚱한 그램을 보게 된다.
/// 정본: 260128_svn/AIATUSW/Model/STFT/ArGramCodec.cs
/// </summary>
public class GramConverterTests
{
    private static LegacyGrm Make(LegacyGrmKind kind, string tag = "") => new()
    {
        Kind = kind,
        GramTag = tag,
        FrameCount = 2,
        BinCount = 3,
        StartFreq = 0f,
        EndFreq = 100f,
        Resolution = 50f,
        Amplitude = new float[6],
    };

    [Fact]
    public void AiSnippet_태그는_A0_다()
    {
        // ai_*.grm 은 AR 그램. S0(STFT 스펙트로그램)과 서로 다른 자료다.
        Assert.Equal("A0", GramConverter.ToR8Tag(Make(LegacyGrmKind.AiSnippet)));
    }

    [Theory]
    [InlineData("L", "L0")]
    [InlineData("D", "D0")]
    [InlineData("V2", "V2")]
    [InlineData("V", "V1")]   // 대역 번호가 없으면 V1
    public void 수동계열_태그_매핑(string legacyTag, string expected)
    {
        Assert.Equal(expected, GramConverter.ToR8Tag(Make(LegacyGrmKind.NbSnippet, legacyTag)));
    }

    [Fact]
    public void RawFloat_는_L0()
    {
        Assert.Equal("L0", GramConverter.ToR8Tag(Make(LegacyGrmKind.RawFloat)));
    }

    [Fact]
    public void ForceTag_는_원본종류보다_우선한다()
    {
        // 타겟 컬럼(STD_AI_SNIPPET.GRAM_FILE)이 요구하는 규약이 원본 파일 종류를 이긴다.
        var r = GramConverter.ToR8(Make(LegacyGrmKind.NbSnippet, "L"), null, forceTag: "A0");
        Assert.True(r.Ok);
        Assert.Equal("A0", r.Tag);
        Assert.Equal((byte)'A', r.Data[0]);
        Assert.Equal((byte)'0', r.Data[1]);
    }

    [Fact]
    public void 출력은_66B_헤더_뒤에_프레임당_TS16과_float가_온다()
    {
        // NB 계열(L0/D0/V)은 프레임마다 [TS16 + float[bin]].
        var g = Make(LegacyGrmKind.NbSnippet, "L");
        var r = GramConverter.ToR8(g);
        Assert.True(r.Ok);
        Assert.Equal(66 + g.FrameCount * (16 + g.BinCount * sizeof(float)), r.Data.Length);
    }

    [Theory]
    [InlineData(3)]      // bin 이 1601 이 아니어도(읽기 쪽 하위호환은 1601 만 알아본다) 정본이어야 한다
    [InlineData(1601)]
    public void AiSnippet_A0_는_프레임_TS_없는_R10_이다(int bins)
    {
        // NAIMS2 ArGramCodec.Serialize/ResolveFrameLayout: 정본 = 66 + FC × bin × 4, 프레임 TS 없음.
        // 「프레임 TS 판」은 bin==1601 일 때만 읽히므로 정본으로 써야 bin≠1601 자료가 밀려 그려지지 않는다.
        var g = new LegacyGrm
        {
            Kind = LegacyGrmKind.AiSnippet, FrameCount = 2, BinCount = bins,
            StartFreq = 0f, EndFreq = 100f, Resolution = 1f,
            StartTimeMs = 1_000, EndTimeMs = 3_000, DetDate = new DateTime(2026, 8, 19),
            Amplitude = new float[2 * bins],
        };
        var r = GramConverter.ToR8(g);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("A0", r.Tag);
        Assert.Equal(66 + 2L * bins * sizeof(float), r.Data.Length);

        // 적분시간은 원본에 없으므로 (끝 − 시작) ÷ 프레임 수 — NAIMS2 Serialize 와 같다(헤더 38..41).
        Assert.Equal(1.0f, BitConverter.ToSingle(r.Data, 38), 3);
    }

    [Fact]
    public void NbSnippet_은_원본_BYTE_를_전시값_그대로_저장한다()
    {
        // 레거시 BYTE 는 화면에 보이던 값이다 — NAIMS2 12-04 규약(전시값 0~255 정수, 읽을 때 변환 없음)과 같다.
        // 역산 값(선형)을 넣으면 NAIMS2 가 「옛 규약」으로 보고 읽는 사람의 프리셋 A/B(기본 140/10)로 다시 만들어 원화면보다 어두워진다.
        byte[] body = { 0, 4, 40, 252, 255, 100 };
        var g = new LegacyGrm
        {
            Kind = LegacyGrmKind.NbSnippet, GramTag = "L", FrameCount = 2, BinCount = 3,
            StartFreq = 0f, EndFreq = 20f, Resolution = 10f,
            StartTimeMs = 1_000, EndTimeMs = 2_000, DetDate = new DateTime(2026, 8, 19),
            Amplitude = new float[6] { 9f, 9f, 9f, 9f, 9f, 9f },          // 역산 값(미리보기용) — 저장 값이 아니다
            DisplayAmplitude = Array.ConvertAll(body, b => (float)b),
        };
        var r = GramConverter.ToR8(g);
        Assert.True(r.Ok, r.Message);
        for (int f = 0; f < 2; f++)
            for (int b = 0; b < 3; b++)
                Assert.Equal(body[f * 3 + b], BitConverter.ToSingle(r.Data, 66 + f * (16 + 12) + 16 + b * 4));
    }

    [Fact]
    public void 근거가_없는_RawFloat_은_원본_그대로_저장한다()
    {
        var amp = new float[] { 0.25f, 1.5f, 2f, 3f, 4f, 5f };
        var g = new LegacyGrm
        {
            Kind = LegacyGrmKind.RawFloat, FrameCount = 2, BinCount = 3, StartFreq = 0f, EndFreq = 20f, Resolution = 10f,
            StartTimeMs = 1_000, EndTimeMs = 2_000, DetDate = new DateTime(2026, 8, 19), Amplitude = amp,
        };
        var r = GramConverter.ToR8(g);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(0.25f, BitConverter.ToSingle(r.Data, 66 + 16));
    }

    // ══════════ [NAIMS-ISSUE:NB-GRAM-R8] 협대역 스니펫 그램 바이트 규격 ══════════
    /// <summary>
    /// 협대역 스니펫 그램은 <b>R8 66B</b> 다 — 순수 float 이 아니다.
    ///
    /// 이 규격을 두 번 틀렸고 두 번 다 조용히 지나갔다. INSERT 는 성공하고 길이도 그럴듯해서,
    /// 화면을 열어 보기 전에는 아무 신호가 없다. 정본(260128_svn) 세 곳이 일치한다:
    ///   · Model/StdClassfDB/NBSnippet.cs        — 66B 먼저 시도, 실패 시 "RAW-FALLBACK"(구포맷)
    ///   · Common/Migration/R8SnippetMigrator.cs — 구 raw-float 을 66B 로 일괄 재직렬화하는 도구
    ///   · Model/NbGrmInfo.cs                    — 바이트 규격 원본
    ///
    /// 본문 배치는 <b>진폭전용</b>: 프레임마다 [TS16 + float[bin]]. 태그가 L0/V 여도 그렇다 —
    /// 파서가 태그가 아니라 본문 길이로 레이아웃을 정하고, DemonAmpOnly 를 먼저 시도하기 때문이다.
    /// </summary>
    [Theory]
    [InlineData("L", "L0")]
    [InlineData("D", "D0")]
    [InlineData("V2", "V2")]
    public void NbSnippet_R8_66B_진폭전용_배치(string legacyTag, string expectTag)
    {
        const int Frames = 4, Bins = 7;
        var g = new LegacyGrm
        {
            Kind = LegacyGrmKind.NbSnippet,
            GramTag = legacyTag,
            FrameCount = Frames,
            BinCount = Bins,
            StartFreq = 10f,
            EndFreq = 70f,
            Resolution = 10f,
            StartTimeMs = 1_000,
            EndTimeMs = 5_000,
            DetDate = new DateTime(2026, 8, 19),
            Amplitude = new float[Frames * Bins],
        };

        var r = GramConverter.ToR8(g);

        Assert.True(r.Ok, r.Message);
        Assert.Equal(expectTag, r.Tag);

        // 선두 2B 는 ASCII 태그
        Assert.Equal((byte)expectTag[0], r.Data[0]);
        Assert.Equal((byte)expectTag[1], r.Data[1]);

        // 본문 = 프레임 × (TS16 + float[bin]) — AutoLine 이 끼면 이 등식이 깨진다
        long body = r.Data.Length - GramHeader66.TotalSize;
        Assert.Equal((long)Frames * (GramHeader66.TimestampSize + Bins * sizeof(float)), body);

        // 헤더를 되읽어 프레임 수가 일치해야 한다(정본 마이그레이터도 왕복 검증을 건다)
        var h = GramHeader66.TryRead(r.Data);
        Assert.NotNull(h);
        Assert.Equal(Frames, h!.FrameCount);
        Assert.Equal(10.0, h.StartFreq, 3);
        Assert.Equal(70.0, h.EndFreq, 3);
    }

    /// <summary>순수 float(헤더 없음)은 <b>구포맷</b>이다 — 길이가 66B 규격과 절대 같을 수 없다.</summary>
    [Fact]
    public void NbSnippet_순수float_은_66B_와_길이가_다르다()
    {
        const int Frames = 4, Bins = 7;
        long rawFloatLen = (long)Frames * Bins * sizeof(float);
        long r8Len = GramHeader66.TotalSize + (long)Frames * (GramHeader66.TimestampSize + Bins * sizeof(float));
        Assert.NotEqual(rawFloatLen, r8Len);
    }
}
