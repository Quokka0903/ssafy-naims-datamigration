using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// 그램(스펙트로그램) 열지도 그리기 — 축 규약 · MAX 집약 · 시간줄별 자동대비 · Parula.
public static partial class PreviewRenderer
{

    // ── 공통 ────────────────────────────────────────────────────────

    /// <summary>
    /// 저장된 진폭 값이 어느 영역인지. 전시 전에 로그를 걸어야 하는지가 여기서 갈린다.
    /// 정본 근거는 LegacyGrmReader 클래스 주석(AAS·CDMU 교차확인) 참조.
    /// </summary>
    public enum GramAmplitudeDomain
    {
        /// <summary>판단 근거 없음 — 손대지 않고 그대로 그린다.</summary>
        Unknown,
        /// <summary>선형 진폭(NB L0/D0/V*, S0). 전시 전 log10 을 건다.</summary>
        Linear,
        /// <summary>이미 로그/ dB 영역(AI A0). 그대로 그린다.</summary>
        Db
    }

    /// <summary>R8 2바이트 태그로 값 영역을 정한다.</summary>
    private static GramAmplitudeDomain DomainOfR8Tag(string tag) => tag switch
    {
        "A0" => GramAmplitudeDomain.Db,       // AR 그램 — 상대 dB
        "L0" or "D0" or "S0" => GramAmplitudeDomain.Linear,
        _ => tag.Length == 2 && tag[0] == 'V' ? GramAmplitudeDomain.Linear
                                              : GramAmplitudeDomain.Unknown
    };

    /// <summary>선형 저장분에 log10 을 걸어 전시 영역으로 옮긴다. 0 이하·비정상 값은 건드리지 않는다.</summary>
    private static float[] ToDisplayDomain(float[] amp, GramAmplitudeDomain domain)
    {
        if (domain != GramAmplitudeDomain.Linear) return amp;

        var outv = new float[amp.Length];
        for (int i = 0; i < amp.Length; i++)
        {
            float v = amp[i];
            outv[i] = v > 0f && float.IsFinite(v) ? (float)Math.Log10(v) : float.NaN;
        }
        return outv;
    }

    /// <summary>캡션 꼬리에 붙일 값 영역 표기 — 화면이 무엇을 그린 것인지 남긴다.</summary>
    private static string DomainText(GramAmplitudeDomain d) => d switch
    {
        GramAmplitudeDomain.Linear => " · 선형 저장분에 log10 적용",
        GramAmplitudeDomain.Db     => " · dB 저장분 그대로",
        _ => " · 값 영역 미상 — 변환 없이 표시"
    };

    /// <summary>진폭 배열(frame-major)을 그램 이미지로 그린다. 값 범위는 실제 분포로 정규화한다.</summary>
    // [찾기:그램전시] [NAIMS-ISSUE:GRAM-AXES]
    //   그램은 <b>가로=주파수 · 세로=시간</b> 으로 그린다. 축을 바꿔 그리면 토널선(세로줄)이
    //   가로줄로 보여서, 맞게 이관된 그램도 "깨진 것" 처럼 보인다.
    //   정본 두 곳이 같은 규약이다:
    //     · AAS(C++) Library_Gram/GramToBmp.cpp — 플롯 폭 = iBinWidth, 높이 = iFrameCount,
    //       X축 눈금 iXPos = (fFreq - fStartFreq) / fBinResol  → 좌측이 시작 주파수.
    //     · 현 솔루션 DigitalTwin/Controls/SignalAnalysis/GramControl.Rendering.cs
    //       TransposeAxes 분기 — "X=주파수(너비), Y=시간(높이) / 시간0=하단(↑증가)".
    //   시간 방향도 정본을 따른다 — 프레임 0 이 <b>아래</b>, 위로 갈수록 나중이다.
    //
    //   축만큼 중요한 두 가지를 함께 옮겨 왔다. 이게 없으면 축을 고쳐도 화면은 여전히 잡음이다:
    //     ① 축소는 <b>MAX 집약</b>(피크 보존). 점추출하면 1592빈을 900px 로 줄이는 순간
    //        토널선이 통째로 사라진다 — 이 창은 "선이 있나" 를 보는 창이므로 치명적이다.
    //     ② 대비는 <b>시간줄별 mean~max 자동대비</b>. 전체 min~max 로 정규화하면
    //        한 프레임의 큰 값 하나가 나머지를 전부 바닥으로 눌러 균일한 얼룩이 된다.
    private static Panel Draw(float[] amp, int bins, int frames, string caption,
                              GramAxes? axes = null,
                              GramAmplitudeDomain domain = GramAmplitudeDomain.Unknown)
    {
        if (bins <= 0 || frames <= 0) return new Panel(null, caption, "프레임/빈 수가 0 입니다.");
        if ((long)bins * frames > amp.Length) frames = amp.Length / bins;
        if (frames <= 0) return new Panel(null, caption, "진폭 배열이 빈 수보다 짧습니다.");

        // 저장 영역 → 전시 영역. 아래 자동대비는 (m−mean)/(max−mean) 이라 <b>아핀 변환에는 불변</b>이지만
        // 로그↔선형은 아핀이 아니다 — 선형값을 그대로 넣으면 큰 값이 한 줄을 지배해 저역이 뭉갠다.
        // NAIMS-II 도 선형 저장분을 전시할 때 log10 을 먼저 건다(그래서 여기서도 먼저 건다).
        // ×A+B 는 자동대비에서 상쇄되므로 붙이지 않는다.
        amp = ToDisplayDomain(amp, domain);

        // 출력 크기 — 없는 해상도를 지어내지 않는다(확대는 WPF 가 NearestNeighbor 로).
        int width = Math.Min(900, bins);     // 가로 = 주파수
        int height = Math.Min(420, frames);   // 세로 = 시간
        if (width <= 0 || height <= 0) return new Panel(null, caption, "표시 크기를 정할 수 없습니다.");

        // 시간줄(프레임)별 평균·최대 — 자동 대비 기준.
        var (lineMean, lineMax, lo, hi) = LineStats(amp, bins, frames);

        var (px, stride) = PaintHeat(amp, bins, frames, width, height, lineMean, lineMax);
        var heat = ToBitmap(px, width, height, stride);
        var framed = WithAxes(heat, width, height, bins, frames, axes);
        return new Panel(framed,
            $"{caption} · 가로=주파수 {bins:N0}빈 · 세로=시간 {frames:N0}프레임(아래가 처음) · 값 {lo:0.##}~{hi:0.##}");
    }

    /// <summary>시간줄(프레임)별 평균 · 최대와 전체 최소 · 최대(NaN · Inf 제외).</summary>
    private static (float[] Mean, float[] Max, float Lo, float Hi) LineStats(float[] amp, int bins, int frames)
    {
        var lineMean = new float[frames];
        var lineMax = new float[frames];
        float lo = float.MaxValue, hi = float.MinValue;
        for (int f = 0; f < frames; f++)
        {
            int off = f * bins;
            double sum = 0; float mx = float.NegativeInfinity; int n = 0;
            for (int b = 0; b < bins; b++)
            {
                float v = amp[off + b];
                if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                sum += v; n++;
                if (v > mx) mx = v;
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            lineMean[f] = n > 0 ? (float)(sum / n) : 0f;
            lineMax[f] = float.IsNegativeInfinity(mx) ? 0f : mx;
        }
        if (lo > hi) { lo = 0; hi = 1; }
        return (lineMean, lineMax, lo, hi);
    }

    /// <summary>width×height 화면으로 축소(MAX 집약)하며 시간줄별 mean~max 자동대비로 칠한다. 프레임 0 이 아래.</summary>
    private static (byte[] Px, int Stride) PaintHeat(
        float[] amp, int bins, int frames, int width, int height, float[] lineMean, float[] lineMax)
    {
        var px = NewCanvas(width, height, out int stride);
        for (int oy = 0; oy < height; oy++)
        {
            int f0 = (int)((long)oy * frames / height);
            int f1 = (int)((long)(oy + 1) * frames / height);
            if (f1 <= f0) f1 = f0 + 1;

            float aMean = 0f, aMax = float.NegativeInfinity;
            for (int f = f0; f < f1 && f < frames; f++)
            {
                aMean += lineMean[f];
                if (lineMax[f] > aMax) aMax = lineMax[f];
            }
            aMean /= Math.Max(1, Math.Min(f1, frames) - f0);

            int y = height - 1 - oy;   // 프레임 0 이 아래
            for (int ox = 0; ox < width; ox++)
            {
                int b0 = (int)((long)ox * bins / width);
                int b1 = (int)((long)(ox + 1) * bins / width);
                if (b1 <= b0) b1 = b0 + 1;

                float m = CellMax(amp, bins, frames, f0, f1, b0, b1);   // 피크 보존
                float denom = aMax - aMean;
                float t = float.IsNegativeInfinity(m) || denom <= 1e-12f
                    ? 0f : Math.Clamp((m - aMean) / denom, 0f, 1f);

                var (r, gg, bl) = Heat(t);
                SetPx(px, stride, ox, y, r, gg, bl);
            }
        }
        return (px, stride);
    }

    /// <summary>프레임 [f0,f1) × 빈 [b0,b1) 칸의 최대값(NaN · Inf 제외). 값이 없으면 -∞.</summary>
    private static float CellMax(float[] amp, int bins, int frames, int f0, int f1, int b0, int b1)
    {
        float m = float.NegativeInfinity;
        for (int f = f0; f < f1 && f < frames; f++)
        {
            int rb = f * bins;
            for (int b = b0; b < b1 && b < bins; b++)
            {
                float v = amp[rb + b];
                if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                if (v > m) m = v;
            }
        }
        return m;
    }

    private static readonly float[][] ParulaLut = new float[][]
    {
    new[]{0.2081f,0.1663f,0.5292f}, new[]{0.2116f,0.1898f,0.5777f},
    new[]{0.2123f,0.2138f,0.6270f}, new[]{0.2081f,0.2386f,0.6771f},
    new[]{0.1959f,0.2645f,0.7279f}, new[]{0.1707f,0.2919f,0.7792f},
    new[]{0.1253f,0.3242f,0.8303f}, new[]{0.0591f,0.3598f,0.8683f},
    new[]{0.0117f,0.3875f,0.8820f}, new[]{0.0060f,0.4086f,0.8828f},
    new[]{0.0165f,0.4266f,0.8786f}, new[]{0.0329f,0.4430f,0.8720f},
    new[]{0.0498f,0.4586f,0.8641f}, new[]{0.0629f,0.4737f,0.8554f},
    new[]{0.0723f,0.4887f,0.8467f}, new[]{0.0779f,0.5040f,0.8384f},
    new[]{0.0793f,0.5200f,0.8312f}, new[]{0.0749f,0.5375f,0.8263f},
    new[]{0.0641f,0.5570f,0.8240f}, new[]{0.0488f,0.5772f,0.8228f},
    new[]{0.0343f,0.5966f,0.8199f}, new[]{0.0265f,0.6137f,0.8135f},
    new[]{0.0239f,0.6287f,0.8038f}, new[]{0.0231f,0.6418f,0.7913f},
    new[]{0.0228f,0.6535f,0.7768f}, new[]{0.0267f,0.6642f,0.7607f},
    new[]{0.0384f,0.6743f,0.7436f}, new[]{0.0590f,0.6838f,0.7254f},
    new[]{0.0843f,0.6928f,0.7062f}, new[]{0.1133f,0.7015f,0.6859f},
    new[]{0.1453f,0.7098f,0.6646f}, new[]{0.1801f,0.7177f,0.6424f},
    new[]{0.2178f,0.7250f,0.6193f}, new[]{0.2586f,0.7317f,0.5954f},
    new[]{0.3022f,0.7376f,0.5712f}, new[]{0.3482f,0.7424f,0.5473f},
    new[]{0.3953f,0.7459f,0.5244f}, new[]{0.4420f,0.7481f,0.5033f},
    new[]{0.4871f,0.7491f,0.4840f}, new[]{0.5300f,0.7491f,0.4661f},
    new[]{0.5709f,0.7485f,0.4494f}, new[]{0.6099f,0.7473f,0.4337f},
    new[]{0.6473f,0.7456f,0.4188f}, new[]{0.6834f,0.7435f,0.4044f},
    new[]{0.7184f,0.7411f,0.3905f}, new[]{0.7525f,0.7384f,0.3768f},
    new[]{0.7858f,0.7356f,0.3633f}, new[]{0.8185f,0.7327f,0.3498f},
    new[]{0.8507f,0.7299f,0.3360f}, new[]{0.8824f,0.7274f,0.3217f},
    new[]{0.9139f,0.7258f,0.3063f}, new[]{0.9450f,0.7261f,0.2886f},
    new[]{0.9739f,0.7314f,0.2666f}, new[]{0.9938f,0.7455f,0.2403f},
    new[]{0.9990f,0.7653f,0.2164f}, new[]{0.9955f,0.7861f,0.1967f},
    new[]{0.9880f,0.8066f,0.1794f}, new[]{0.9789f,0.8271f,0.1633f},
    new[]{0.9697f,0.8481f,0.1475f}, new[]{0.9626f,0.8705f,0.1309f},
    new[]{0.9589f,0.8949f,0.1132f}, new[]{0.9598f,0.9218f,0.0948f},
    new[]{0.9661f,0.9514f,0.0755f}, new[]{0.9763f,0.9831f,0.0538f},
    };

    // 현 솔루션 기본 컬러맵(Parula) — 화면에서 본 색과 이 창의 색이 달라 보이면
    // 사람은 "다른 자료"라고 의심하게 된다. 색까지 정본을 따른다.
    private static (byte r, byte g, byte b) Heat(float t)
    {
        float idx = Math.Clamp(t, 0f, 1f) * 63f;
        int i0 = (int)idx;
        if (i0 >= 63)
        {
            var c63 = ParulaLut[63];
            return (B(c63[0]), B(c63[1]), B(c63[2]));
        }
        if (i0 < 0) i0 = 0;
        float frac = idx - i0;
        float r = ParulaLut[i0][0] + (ParulaLut[i0 + 1][0] - ParulaLut[i0][0]) * frac;
        float g = ParulaLut[i0][1] + (ParulaLut[i0 + 1][1] - ParulaLut[i0][1]) * frac;
        float b = ParulaLut[i0][2] + (ParulaLut[i0 + 1][2] - ParulaLut[i0][2]) * frac;
        return (B(r), B(g), B(b));
    }

    private static byte B(float v) => (byte)Math.Clamp(v * 255f, 0f, 255f);

    /// <summary>프레임당 TS16 바이트 수. A0(R10)는 0 — <see cref="GramConverter.FrameTsBytes"/>.</summary>
    private static int FrameTs(byte[] blob, int frames)
    {
        if (frames <= 0 || blob.Length < 2) return GramHeader66.TimestampSize;
        long perFrame = (blob.Length - GramHeader66.TotalSize) / frames;
        return GramConverter.FrameTsBytes(new string(new[] { (char)blob[0], (char)blob[1] }), perFrame);
    }

    /// <summary>R8 본문에서 빈 수를 역산한다: 본문 = (TS16 + float[bin]) × frame (A0 는 TS16 없음).</summary>
    private static int BinsFromR8(byte[] blob, int frames)
    {
        if (frames <= 0) return 0;
        long body = blob.Length - GramHeader66.TotalSize;
        long perFrame = body / frames;
        long bins = (perFrame - FrameTs(blob, frames)) / sizeof(float);
        return bins > 0 && bins < 100000 ? (int)bins : 0;
    }

    private static float[] ReadR8Frames(byte[] blob, int frames, int bins)
    {
        var amp = new float[(long)frames * bins];
        int pos = GramHeader66.TotalSize;
        int ts = FrameTs(blob, frames);
        int frameBytes = ts + bins * sizeof(float);
        for (int f = 0; f < frames; f++)
        {
            int src = pos + f * frameBytes + ts;
            if (src + bins * sizeof(float) > blob.Length) break;
            Buffer.BlockCopy(blob, src, amp, f * bins * sizeof(float), bins * sizeof(float));
        }
        return amp;
    }
}
