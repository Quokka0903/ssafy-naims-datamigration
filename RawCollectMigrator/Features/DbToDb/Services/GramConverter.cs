using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 레거시 .grm → 신규 R8 66B 포맷 변환.
///
/// 출력 레이아웃 (GramHeader66 와 정합):
///   [0..1]   GramType   char[2]    "L0" / "D0" / "V1"~"V4" / "S0"
///   [2..17]  StartTime  TIMESTAMP  8 × UInt16
///   [18..33] EndTime    TIMESTAMP
///   [34..37] FrameCount int32
///   [38..41] IntegralTime float
///   [42..49] BinResolution double
///   [50..57] StartFreq  double
///   [58..65] EndFreq    double
///   이후 프레임마다: TIMESTAMP(16) + float[BinCount]      ("A0" 만 예외 — 프레임 TS 없이 float[BinCount] 만, R10 정본)
///
/// 레거시에는 프레임별 시각이 없으므로 Start~End 를 프레임 수로 균등 분할해 채운다.
/// 진폭은 <b>NAIMS2 12-04 이후 규약의 전시값(0~255 정수)</b>으로 쓴다 — LegacyGrm.DisplayAmplitude
/// (NB = 원본 BYTE 그대로, AI = 3비트 계단 중앙 32·i+16, 근거 없는 종류 RawFloat 만 원본 그대로).
/// 역산 값(Amplitude: NB 선형 · AI 상대 dB)은 미리보기·진단용이다.
/// </summary>
public static class GramConverter
{
    /// <summary>레거시 그램 태그(L/V/D)를 R8 2바이트 태그로 변환.</summary>
    // [NAIMS-ISSUE:AI-GRAM-A0] ai_*.grm 은 AR 그램이므로 태그가 "A0" 다("S0" 아님).
    //   S0 = STFT 스펙트로그램(SpectrogramS0Codec), A0 = AR 그램(ArGramCodec) 으로 서로 다른 자료다.
    //   정본: 260128_svn/AIATUSW/Model/STFT/ArGramCodec.cs (A0Tag0='A', A0Tag1='0').
    //   전시 측 TryDeserialize 는 선두 2B 가 "A0" 가 아니면 legacy 213B 로 간주해 "거부하지 않고
    //   잘못 읽는다" — 태그가 틀리면 오류 없이 엉뚱한 그램이 그려진다.
    public static string ToR8Tag(LegacyGrm g)
    {
        if (g.Kind == LegacyGrmKind.AiSnippet) return "A0";   // 능동식별 스니펫 AR 그램
        if (g.Kind == LegacyGrmKind.RawFloat)  return "L0";   // 정밀분석 협대역 스니펫
        var t = (g.GramTag ?? "").Trim().ToUpperInvariant();
        if (t.Length == 0) return "L0";
        return t[0] switch
        {
            'L' => "L0",
            'D' => "D0",
            // VERNIER 는 대역 번호를 유지한다 (V1~V4). 번호가 없으면 V1.
            'V' => t.Length >= 2 && t[1] is >= '1' and <= '4' ? $"V{t[1]}" : "V1",
            _ => "L0"
        };
    }

    public sealed record ConvertResult(
        bool Ok, byte[] Data, string Tag, int FrameCount, int BinCount, string Message);

    /// <summary>
    /// 레거시 파싱 결과를 R8 66B 바이너리로 변환한다.
    /// </summary>
    /// <param name="baseDate">
    /// 프레임 시각의 기준 날짜. 레거시 NB 헤더의 탐지일자를 우선 쓰고,
    /// 없으면 이 값(보통 DB 의 DET_DATE)을 쓴다.
    /// </param>
    /// <param name="forceTag">
    /// 2바이트 태그를 강제한다(예: STD_AI_SNIPPET.GRAM_FILE 은 원본 종류와 무관하게 항상 "A0").
    /// 타겟 컬럼이 요구하는 규약이 원본 파일 종류보다 우선하기 때문이다. null 이면 원본에서 산출.
    /// </param>
    /// <param name="fallbackStart">
    /// 레거시 헤더에 <b>시각이 없을 때</b> 쓸 절대 시작 시각(보통 DB 행의 DET_DATE + A_START_TIME).
    ///
    /// [NAIMS-ISSUE:SNIPPET-ABS-TIME] 헤더가 비었다고 자정을 적어 넣으면, 그 blob 을 읽는 쪽은
    /// "자정에 잡힌 신호" 로 읽는다 — 없는 값을 없는 채로 두는 것이 아니라 <b>틀린 값을 새로 만드는</b> 것이다.
    /// 자료 안에 시각이 남아 있으면(행의 A_START_TIME) 그것을 쓰는 편이 언제나 낫다.
    /// </param>
    public static ConvertResult ToR8(LegacyGrm g, DateTime? baseDate = null, string? forceTag = null,
                                     DateTime? fallbackStart = null, DateTime? fallbackEnd = null)
    {
        if (!g.Ok)
            return new ConvertResult(false, Array.Empty<byte>(), "", 0, 0, g.Error ?? "파싱 실패");

        if (g.Kind == LegacyGrmKind.R8)
            return new ConvertResult(false, Array.Empty<byte>(), g.GramTag, g.FrameCount, g.BinCount,
                "이미 R8 포맷 — 변환 불필요");

        int frames = g.FrameCount, bins = g.BinCount;
        if (frames <= 0 || bins <= 0)
            return new ConvertResult(false, Array.Empty<byte>(), "", 0, 0, "프레임/빈 수가 비정상");

        var (start, end) = ResolveTimeRange(g, baseDate, fallbackStart, fallbackEnd);

        // 레거시 Resolution 이 비어 있으면 주파수 범위에서 산출한다.
        double binRes = g.Resolution > 0
            ? g.Resolution
            : (bins > 1 ? (g.EndFreq - g.StartFreq) / (bins - 1) : 0.0);

        string tag = forceTag is { Length: 2 } ft ? ft : ToR8Tag(g);
        var output = WriteR8(g, tag, start, end, frames, bins, binRes);

        var msg = $"{g.KindText} → R8 '{tag}'  |  {frames}프레임 × {bins}빈  |  {output.Length:N0} B";
        if (g.Kind == LegacyGrmKind.RawFloat)
            msg += "   ※ 헤더가 없어 주파수·시각 정보는 DB(FREQ_MIN/MAX, DET_DATE)에서 채워야 함";
        return new ConvertResult(true, output, tag, frames, bins, msg);
    }

    /// <summary>
    /// 절대 시작 · 끝 시각. 레거시 헤더(날짜 + 자정 이후 ms)로 만들고, 헤더에 쓸 만한 시간 범위가 없으면
    /// (둘 다 0 이거나 끝&lt;시작) 넘겨받은 값으로 대신한다. 끝이 시작보다 앞서면 시작으로 맞춘다.
    /// </summary>
    private static (DateTime Start, DateTime End) ResolveTimeRange(
        LegacyGrm g, DateTime? baseDate, DateTime? fallbackStart, DateTime? fallbackEnd)
    {
        var day = g.DetDate ?? baseDate ?? DateTime.Today;
        var start = day.AddMilliseconds(Math.Max(0, g.StartTimeMs));
        var end   = day.AddMilliseconds(Math.Max(0, g.EndTimeMs));

        bool headerHasTime = g.EndTimeMs > g.StartTimeMs && g.StartTimeMs > 0;
        if (!headerHasTime && fallbackStart is { } fs)
        {
            start = fs;
            end = fallbackEnd is { } fe && fe > fs ? fe : fs;
        }
        if (end < start) end = start;
        return (start, end);
    }

    /// <summary>
    /// R8 66B 공통 헤더 + 프레임을 쓴다. 프레임 시각은 균등 분할한다.
    /// 프레임 꼴은 태그가 정한다: "A0"(AR 그램)은 <b>프레임 TS 없이 float[bins] 만</b>(R10 정본), 그 밖은 [TS16 + float[bins]].
    /// </summary>
    private static byte[] WriteR8(LegacyGrm g, string tag, DateTime start, DateTime end,
                                  int frames, int bins, double binRes)
    {
        // [NAIMS-ISSUE:AI-A0-R10] NAIMS2 ArGramCodec.Serialize 는 항상 프레임 TS 없는 R10 으로 쓴다. 「프레임 TS 판」은
        //   bin 이 정확히 1601 일 때만 길이로 알아보는 읽기 전용 하위호환이라, 정본으로 쓰지 않으면 bin≠1601 자료가 4칸씩 밀려 그려진다(오류 없음).
        bool frameTs = tag != "A0";
        int frameBytes = (frameTs ? GramHeader66.TimestampSize : 0) + bins * sizeof(float);
        var output = new byte[GramHeader66.TotalSize + (long)frames * frameBytes];

        // 적분시간: 원본에 없으면(AI 헤더에는 없다) NAIMS2 와 같이 구간÷프레임 수로 채운다(서버 규약 End = Start + FC × IT).
        //   구간이 없으면 0 그대로 둔다(값을 지어내지 않는다).
        float integralTime = g.IntegralTime;
        if (!frameTs && integralTime <= 0f && frames > 0 && end > start)
            integralTime = (float)((end - start).TotalSeconds / frames);

        int pos = 0;
        output[pos++] = (byte)tag[0];
        output[pos++] = (byte)tag[1];
        WriteTimestamp(output, ref pos, start);
        WriteTimestamp(output, ref pos, end);
        WriteInt32(output, ref pos, frames);
        WriteSingle(output, ref pos, integralTime);
        WriteDouble(output, ref pos, binRes);
        WriteDouble(output, ref pos, g.StartFreq);
        WriteDouble(output, ref pos, g.EndFreq);
        // pos == 66

        // 프레임 시각을 균등 분할한다. [찾기:그램시각] 100 ns 틱으로 나눈다 —
        //   ms 로 나누면 datetime2(7)·SQL_TIMESTAMP_STRUCT 가 담을 수 있는 자리를 우리가 먼저 버린다.
        //   간격을 먼저 구해 누적하지 않고 (전체 × f / (frames-1)) 로 비례 계산한다 —
        //   간격 누적은 나눗셈 나머지가 쌓여 마지막 프레임이 끝 시각에 1틱 못 미친다.
        long spanTicks = frames > 1 ? (end - start).Ticks : 0L;
        int lastFrame = frames - 1;

        // 저장 값: 근거가 있는 종류(NB·AI)는 전시값, 없으면(RawFloat) 원본 그대로. 근거는 LegacyGrm.DisplayAmplitude.
        var amp = g.DisplayAmplitude.Length > 0 ? g.DisplayAmplitude : g.Amplitude;
        for (int f = 0; f < frames; f++)
        {
            if (frameTs)
                WriteTimestamp(output, ref pos,
                    lastFrame > 0 ? start.AddTicks(spanTicks * f / lastFrame) : start);

            int srcOffset = f * bins;
            int copy = Math.Min(bins, Math.Max(0, amp.Length - srcOffset));
            if (copy > 0)
                Buffer.BlockCopy(amp, srcOffset * sizeof(float), output, pos, copy * sizeof(float));
            pos += bins * sizeof(float);   // 부족분은 0 으로 남긴다
        }
        return output;
    }

    /// <summary>AR 그램(A0)을 「프레임 TS 판」으로 알아보는 bin 수. 클라이언트 ArGramCodec 의 하위호환 읽기 규칙과 같다.</summary>
    internal const int ArLegacyTsBins = 1601;

    /// <summary>
    /// R8 본문의 프레임당 TS16 바이트 수(16 또는 0). A0 는 프레임 TS 없는 R10 이 정본이고,
    /// 옛 「TS 판」은 프레임이 정확히 16 + 1601×4 바이트일 때만 알아본다(클라이언트와 같은 길이 규칙).
    /// 그 밖의 태그(S0·L0 등)는 항상 TS 판이다.
    /// </summary>
    internal static int FrameTsBytes(string tag, long perFrameBytes) =>
        tag == "A0" && perFrameBytes != GramHeader66.TimestampSize + (long)ArLegacyTsBins * sizeof(float)
            ? 0 : GramHeader66.TimestampSize;

    /// <summary>
    /// 이미 R8 인 AI 그램을 A0(R10 — 프레임 TS 없음)으로 맞춘다. 이미 R10 이면 같은 배열을 돌려준다.
    /// 해석할 수 없으면(헤더 불량·길이가 프레임 수로 안 나뉨·빈 수가 정수가 아님) 그대로 돌려준다.
    /// </summary>
    internal static byte[] ToArR10(byte[] r8)
    {
        var h = GramHeader66.TryRead(r8);
        if (h == null || h.FrameCount <= 0) return r8;
        long body = r8.Length - GramHeader66.TotalSize;
        long perFrame = body / h.FrameCount;
        if (body != perFrame * h.FrameCount) return r8;
        int ts = FrameTsBytes(h.GramType, perFrame);
        if (ts == 0) return r8;                        // 이미 R10(A0)
        long floatBytes = perFrame - ts;
        if (floatBytes <= 0 || floatBytes % sizeof(float) != 0) return r8;

        var output = new byte[GramHeader66.TotalSize + (long)h.FrameCount * floatBytes];
        Buffer.BlockCopy(r8, 0, output, 0, GramHeader66.TotalSize);
        output[0] = (byte)'A'; output[1] = (byte)'0';
        // 적분시간이 비어 있으면 WriteR8 과 같이 구간÷프레임 수로 채운다(서버 규약 End = Start + FC × IT).
        const int integralOffset = GramHeader66.TagSize + 2 * GramHeader66.TimestampSize + sizeof(int);
        if (h.IntegralTime <= 0f && h.EndTime > h.StartTime)
            BitConverter.GetBytes((float)((h.EndTime - h.StartTime).TotalSeconds / h.FrameCount)).CopyTo(output, integralOffset);
        for (int f = 0; f < h.FrameCount; f++)
            Buffer.BlockCopy(r8, GramHeader66.TotalSize + (int)(f * perFrame) + ts,
                             output, GramHeader66.TotalSize + (int)(f * floatBytes), (int)floatBytes);
        return output;
    }

    /// <summary>파일을 읽어 곧바로 R8 바이너리로 변환한다.</summary>
    public static ConvertResult ConvertFile(string path, DateTime? baseDate = null)
        => ToR8(LegacyGrmReader.Read(path), baseDate);

    // ── 진단용 요약 ──────────────────────────────────────────────

    public sealed class GramInspection
    {
        public string FilePath { get; init; } = "";
        public long FileSize { get; init; }
        public string DetectedTag { get; init; } = "";
        public bool IsR8Header { get; init; }
        public GramHeader66? Header { get; init; }
        public LegacyGrm? Legacy { get; init; }
        public int EstimatedBinCount { get; init; }
        public string Diagnostic { get; init; } = "";
    }

    /// <summary>
    /// .grm 을 판별해 요약한다. R8 이면 66B 헤더를, 레거시면 NB/AI 헤더를 해석한다.
    /// </summary>
    public static GramInspection Inspect(string filePath)
    {
        var fi = new FileInfo(filePath);
        if (!fi.Exists)
            return new GramInspection { FilePath = filePath, Diagnostic = "파일 없음" };

        var legacy = LegacyGrmReader.Read(filePath);

        if (legacy.Kind == LegacyGrmKind.R8)
        {
            byte[] head;
            try { head = File.ReadAllBytes(filePath); }
            catch (Exception ex)
            {
                return new GramInspection { FilePath = filePath, FileSize = fi.Length, Diagnostic = "읽기 실패: " + ex.Message };
            }
            var hdr = GramHeader66.TryRead(head);
            return new GramInspection
            {
                FilePath = filePath,
                FileSize = fi.Length,
                DetectedTag = legacy.GramTag,
                IsR8Header = true,
                Header = hdr,
                Legacy = legacy,
                EstimatedBinCount = legacy.BinCount,
                Diagnostic = "신규 R8 66B 헤더 — 변환 불필요."
            };
        }

        return new GramInspection
        {
            FilePath = filePath,
            FileSize = fi.Length,
            DetectedTag = legacy.GramTag,
            IsR8Header = false,
            Legacy = legacy,
            EstimatedBinCount = legacy.BinCount,
            Diagnostic = legacy.Ok
                ? $"{legacy.KindText} 인식 — R8 변환 대상."
                : $"판별 실패: {legacy.Error}"
        };
    }

    // ── 바이너리 쓰기 ────────────────────────────────────────────

    /// <summary>
    /// 16바이트 시각값. [찾기:그램시각] 레이아웃은 <see cref="GramTimestamp"/> 가 정본이다 —
    /// ODBC <c>SQL_TIMESTAMP_STRUCT</c>. 종전 Win32 <c>SYSTEMTIME</c> 레이아웃으로 적으면
    /// 클라이언트가 자리를 밀어 읽는다(같은 16바이트라 길이로는 안 걸린다).
    /// </summary>
    private static void WriteTimestamp(byte[] buf, ref int pos, DateTime dt)
        => GramTimestamp.Write(buf, ref pos, dt);

    private static void WriteInt32(byte[] b, ref int pos, int v)
    {
        BitConverter.TryWriteBytes(b.AsSpan(pos, 4), v);
        pos += 4;
    }

    private static void WriteSingle(byte[] b, ref int pos, float v)
    {
        BitConverter.TryWriteBytes(b.AsSpan(pos, 4), v);
        pos += 4;
    }

    private static void WriteDouble(byte[] b, ref int pos, double v)
    {
        BitConverter.TryWriteBytes(b.AsSpan(pos, 8), v);
        pos += 8;
    }
}
