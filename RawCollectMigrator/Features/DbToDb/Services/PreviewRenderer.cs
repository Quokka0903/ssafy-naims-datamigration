using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:미리보기]
/// <summary>
/// 바이트·파일을 사람이 볼 수 있는 그림으로 바꾼다.
///
/// 이관 검증에서 숫자만으로는 확인되지 않는 것이 있다 — blob 이 "몇 바이트 들어갔다" 는
/// 형식이 맞다는 뜻일 뿐, <b>그 안이 온전한 그램인지</b>는 그려 봐야 안다.
/// 실제로 이 프로젝트에서 AI 그램 태그(A0/S0)와 NB 순수 float 규약을 잘못 잡았던 적이 있는데,
/// 둘 다 INSERT 는 멀쩡히 성공했고 길이도 그럴듯했다.
///
/// 그래서 소스와 타겟을 <b>각자의 규약대로</b> 따로 읽어 나란히 그린다.
/// 소스는 레거시 파싱(.grm 128B/216B 헤더, 원음 WAV), 타겟은 R8 파싱(66B 헤더 또는 순수 float).
/// 같은 그림이 나오면 규약이 맞은 것이고, 다르면 어디가 틀렸는지 눈으로 보인다.
/// </summary>
public static partial class PreviewRenderer
{
    /// <summary>전시 결과 한 장.</summary>
    /// <param name="Image">그려진 그림(실패면 null).</param>
    /// <param name="Caption">무엇을 어떻게 읽었는지 — 판단 근거가 되므로 반드시 남긴다.</param>
    public sealed record Panel(ImageSource? Image, string Caption, string? Error = null);

    // ── 이미지 (국기·영상) ──────────────────────────────────────────

    /// <summary>PNG/JPEG 등 이미지 바이트를 그대로 디코드한다.</summary>
    public static Panel FromImageBytes(byte[]? bytes, string what)
    {
        if (bytes == null || bytes.Length == 0)
            return new Panel(null, $"{what}: 비어 있음 (0 바이트)");
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return new Panel(bmp, $"{what}: {Describe(bytes)} · {bmp.PixelWidth}×{bmp.PixelHeight}");
        }
        catch (Exception ex)
        {
            return new Panel(null, $"{what}: {Describe(bytes)}", "이미지로 디코드할 수 없습니다 — " + ex.Message);
        }
    }

    public static Panel FromImageFile(string? path, string what)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new Panel(null, $"{what}: 파일 없음", path is { Length: > 0 } ? path : null);
        try { return FromImageBytes(File.ReadAllBytes(path), what); }
        catch (Exception ex) { return new Panel(null, $"{what}: 읽기 실패", ex.Message); }
    }

    // ── 그램 ────────────────────────────────────────────────────────

    /// <summary>
    /// 타겟 blob 을 그램으로 읽는다. 규약을 <b>추측하지 않고 순서대로 시도</b>하고,
    /// 무엇으로 읽혔는지 캡션에 남긴다 — 이게 곧 "규약이 맞았나" 의 답이다.
    ///   ① 선두 2B 가 ASCII 태그(A0/S0/L0/D0/V1~4) → R8 66B
    ///   ② 길이가 4의 배수 → 순수 float[] (NB 스니펫 규약)
    /// </summary>
    /// <param name="hint">
    /// blob 에서 못 읽는 축 값을 <b>DB 행에서</b> 받아 온다.
    /// NB 협대역 그램은 순수 float(헤더 없음) 이라 blob 만으로는 주파수도 시각도 알 수 없다 —
    /// 그렇다고 축을 번호로 두면 정작 대조해야 할 값이 화면에 없다.
    /// 그 값들은 STD_*_SNIPPET 행의 FREQ_MIN/FREQ_MAX·SNIPPET_START/END_DATETIME 에 있다.
    /// </param>
    public static Panel FromTargetGramBlob(byte[]? blob, int binHint, string what, GramAxes? hint = null)
    {
        if (blob == null || blob.Length == 0)
            return new Panel(null, $"{what}: 비어 있음 (0 바이트)");

        if (blob.Length >= GramHeader66.TotalSize && IsAsciiTag(blob[0], blob[1]))
        {
            string tag = $"{(char)blob[0]}{(char)blob[1]}";
            var h = GramHeader66.TryRead(blob);
            if (h != null)
            {
                int bins = BinsFromR8(blob, h.FrameCount);
                if (bins > 0 && h.FrameCount > 0)
                {
                    var amp = ReadR8Frames(blob, h.FrameCount, bins);
                    // 헤더가 정본이다. 헤더에 없는 값만 힌트로 메운다.
                    var axes = new GramAxes(
                        h.StartFreq, h.EndFreq,
                        h.HasValidTimeRange ? h.StartTime : hint?.TimeStart,
                        h.HasValidTimeRange ? h.EndTime : hint?.TimeEnd);
                    var dom = DomainOfR8Tag(tag);
                    return Draw(amp, bins, h.FrameCount,
                        $"{what}: R8 66B '{tag}' · {h.FrameCount}프레임 × {bins}빈 · " +
                        RangeText(axes) + DomainText(dom), axes, dom);
                }
                return new Panel(null, $"{what}: R8 66B '{tag}' · 헤더는 읽혔으나 프레임 수·빈 수가 비정상",
                                 $"FrameCount={h.FrameCount}, 본문 {blob.Length - GramHeader66.TotalSize}B");
            }
        }

        if (blob.Length % sizeof(float) == 0)
        {
            int n = blob.Length / sizeof(float);
            var amp = new float[n];
            Buffer.BlockCopy(blob, 0, amp, 0, blob.Length);
            int bins = binHint > 0 ? binHint : 1601;
            int frames = Math.Max(1, n / Math.Max(1, bins));
            // 헤더가 없으므로 축 값은 전적으로 DB 행(hint)에서 온다. 힌트도 없으면 번호로 찍는다.
            // 태그가 없으니 값 영역을 단정할 근거가 없다 — 변환 없이 그리고 그 사실을 캡션에 남긴다.
            return Draw(amp, bins, frames,
                $"{what}: 순수 float[] (헤더 없음) · {n:N0}값 → {frames}프레임 × {bins}빈" +
                (hint != null ? " · " + RangeText(hint) : " · 축 값은 DB 행에서 가져옵니다") +
                DomainText(GramAmplitudeDomain.Unknown),
                hint, GramAmplitudeDomain.Unknown);
        }

        return new Panel(null, $"{what}: {Describe(blob)}",
            "R8 태그도 아니고 길이가 4의 배수도 아닙니다 — 알 수 없는 형식입니다.");
    }

    /// <summary>소스 레거시 .grm 을 그 파서(128B/216B 헤더)로 읽어 그린다.</summary>
    public static Panel FromLegacyGramFile(string? path, string what)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new Panel(null, $"{what}: 파일 없음", path);
        try
        {
            var g = LegacyGrmReader.Read(path);
            if (!g.Ok) return new Panel(null, $"{what}: 파싱 실패", g.Error);
            if (g.Amplitude.Length == 0 || g.BinCount <= 0)
                return new Panel(null, $"{what}: {g.KindText} · 진폭 없음");
            // 레거시 헤더의 시각은 <자정 이후 밀리초> 다. 날짜는 헤더의 DetDate 에 따로 있다.
            // 둘을 합쳐야 절대 시각이 된다 — 날짜가 없으면 시:분:초만 뜻이 있으므로 오늘 날짜에 얹는다.
            DateTime? gs = null, ge = null;
            if (g.EndTimeMs > g.StartTimeMs)
            {
                var day = (g.DetDate ?? DateTime.Today).Date;
                gs = day.AddMilliseconds(g.StartTimeMs);
                ge = day.AddMilliseconds(g.EndTimeMs);
            }
            var gax = new GramAxes(g.StartFreq, g.EndFreq, gs, ge);
            // LegacyGrmReader 가 종류별로 다르게 역산해 둔다 — NB=선형, AI=상대 dB.
            var dom = g.Kind switch
            {
                LegacyGrmKind.NbSnippet => GramAmplitudeDomain.Linear,
                LegacyGrmKind.AiSnippet => GramAmplitudeDomain.Db,
                LegacyGrmKind.R8        => DomainOfR8Tag(g.GramTag),
                _ => GramAmplitudeDomain.Unknown,   // RawFloat: 값 영역 미확정
            };
            return Draw(g.Amplitude, g.BinCount, g.FrameCount,
                $"{what}: {g.KindText} · {g.FrameCount}프레임 × {g.BinCount}빈 · " +
                RangeText(gax) + $" · 태그 '{g.GramTag}'" + DomainText(dom), gax, dom);
        }
        catch (Exception ex) { return new Panel(null, $"{what}: 읽기 실패", ex.Message); }
    }

    // ── 시계열(원음 파형) ───────────────────────────────────────────

    public static Panel FromWaveFile(string? path, string what, DateTime? startTime = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new Panel(null, $"{what}: 파일 없음", path);
        try { return FromWaveBytes(File.ReadAllBytes(path), what, startTime); }
        catch (Exception ex) { return new Panel(null, $"{what}: 읽기 실패", ex.Message); }
    }

    /// <summary>
    /// WAV 바이트에서 PCM 을 뽑아 파형을 그린다.
    /// 레거시 원음은 BWF(bext + fmt + NDID 512B + data) 라 청크를 순회해 data 를 찾는다 —
    /// 헤더 길이를 44 로 가정하면 NDID 512B 를 신호로 읽어 파형이 앞부분부터 망가진다.
    /// </summary>
    public static Panel FromWaveBytes(byte[]? bytes, string what, DateTime? startTime = null)
    {
        if (bytes == null || bytes.Length == 0)
            return new Panel(null, $"{what}: 비어 있음 (0 바이트)");
        try
        {
            if (!TryFindWaveData(bytes, out int dataOff, out int dataLen, out int bits, out int ch, out int rate))
                return new Panel(null, $"{what}: {Describe(bytes)}", "WAV 청크 구조를 찾을 수 없습니다.");

            int step = Math.Max(1, bits / 8 * Math.Max(1, ch));
            int samples = dataLen / step;
            if (samples <= 0) return new Panel(null, $"{what}: 신호 데이터 없음");

            // 폭은 그램과 맞춘다 — 나란히 놓고 같은 시각을 짚어야 하므로 축 길이가 같아야 한다.
            // (900 은 패널보다 넓어 끝이 잘려 "wav 보다 짧게" 보였다. 실제로는 스크롤 밖이었다.)
            const int W = 640, H = 200;
            var px = NewCanvas(W, H, out int stride);
            // 가운데 0선
            for (int x = 0; x < W; x++) SetPx(px, stride, x, H / 2, 60, 60, 75);

            int per = Math.Max(1, samples / W);
            for (int x = 0; x < W; x++)
            {
                float lo = 1f, hi = -1f;
                int s0 = x * per, s1 = Math.Min(samples, s0 + per);
                for (int s = s0; s < s1; s++)
                {
                    float v = ReadSample(bytes, dataOff + s * step, bits);
                    if (v < lo) lo = v; if (v > hi) hi = v;
                }
                if (lo > hi) continue;
                int y0 = (int)((1 - hi) * 0.5f * (H - 1));
                int y1 = (int)((1 - lo) * 0.5f * (H - 1));
                for (int y = Math.Max(0, y0); y <= Math.Min(H - 1, y1); y++)
                    SetPx(px, stride, x, y, 90, 200, 255);
            }
            float sec = rate > 0 ? (float)samples / rate : 0;
            // 파형도 그램 바로 옆에 놓이므로 같은 눈금 규약을 쓴다 — 가로=시간(초).
            var wave = WithWaveAxes(ToBitmap(px, W, H, stride), W, H, sec, startTime);
            return new Panel(wave,
                $"{what}: WAV {rate:N0}Hz · {bits}bit · {ch}ch · {samples:N0}샘플 ({sec:0.00}초)");
        }
        catch (Exception ex) { return new Panel(null, $"{what}: 파형 생성 실패", ex.Message); }
    }


    private static bool IsAsciiTag(byte a, byte b) =>
        a is >= (byte)'A' and <= (byte)'Z' && (b is >= (byte)'0' and <= (byte)'9' || b is >= (byte)'A' and <= (byte)'Z');

    /// <summary>RIFF 청크를 순회해 fmt/data 를 찾는다(bext·NDID 가 앞에 오는 BWF 대응).</summary>
    private static bool TryFindWaveData(byte[] b, out int dataOff, out int dataLen,
                                        out int bits, out int ch, out int rate)
    {
        dataOff = dataLen = 0; bits = 16; ch = 1; rate = 0;
        if (!IsRiff(b)) return false;
        int pos = 12;
        bool haveFmt = false, haveData = false;
        while (pos + 8 <= b.Length)
        {
            string id = $"{(char)b[pos]}{(char)b[pos + 1]}{(char)b[pos + 2]}{(char)b[pos + 3]}";
            int sz = BitConverter.ToInt32(b, pos + 4);
            if (sz < 0 || pos + 8 + sz > b.Length) sz = b.Length - pos - 8;
            int body = pos + 8;
            if (id == "fmt " && sz >= 16)
            {
                ch   = BitConverter.ToInt16(b, body + 2);
                rate = BitConverter.ToInt32(b, body + 4);
                bits = BitConverter.ToInt16(b, body + 14);
                haveFmt = true;
            }
            else if (id == "data") { dataOff = body; dataLen = sz; haveData = true; }
            pos = body + sz + (sz & 1);
            if (haveFmt && haveData) break;
        }
        if (ch <= 0) ch = 1;
        if (bits <= 0) bits = 16;
        return haveData;
    }

    /// <summary>"RIFF" 로 시작하는 12바이트 이상 바이트열인가.</summary>
    private static bool IsRiff(byte[] b) =>
        b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F';

    private static float ReadSample(byte[] b, int off, int bits)
    {
        if (off < 0 || off + bits / 8 > b.Length) return 0;
        return bits switch
        {
            8  => (b[off] - 128) / 128f,
            16 => BitConverter.ToInt16(b, off) / 32768f,
            24 => ((b[off] | (b[off + 1] << 8) | ((sbyte)b[off + 2] << 16))) / 8388608f,
            32 => BitConverter.ToSingle(b, off),
            _  => 0,
        };
    }

    /// <summary>바이트 앞머리로 형식을 알아본다(캡션에 쓸 한 줄).</summary>
    public static string Describe(byte[] b)
    {
        string sig =
            b.Length >= 2 && b[0] == 0x89 && b[1] == 0x50 ? "PNG"
            : b.Length >= 2 && b[0] == 0xFF && b[1] == 0xD8 ? "JPEG"
            : b.Length >= 4 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' ? "RIFF/WAV"
            : b.Length >= 2 && IsAsciiTag(b[0], b[1]) ? $"R8 '{(char)b[0]}{(char)b[1]}'"
            : b.Length % 4 == 0 ? "float[] 가능"
            : "미상";
        return $"{sig} {b.Length:N0}B";
    }
}
