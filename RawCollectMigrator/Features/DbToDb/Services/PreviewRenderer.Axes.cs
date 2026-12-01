using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RawCollectMigrator.Features.DbToDb.Services;

// 눈금(틱) · 축 그리기와 비트맵 도우미.
public static partial class PreviewRenderer
{
    // 절대 시각("12:34:56")이 들어가므로 왼쪽 여백을 넉넉히 둔다.
    private const int AxLeft = 68, AxBottom = 30, AxTop = 8, AxRight = 12;


    // ══════════ 눈금(틱) ══════════
    // [찾기:그램전시]
    // [찾기:그램전시]
    /// <summary>
    /// 그램의 축 실값. 모르는 축은 null 로 두고 <b>번호</b>(빈·프레임)로 표기한다 — 지어내지 않는다.
    ///
    /// 시간은 <b>절대 시각</b>이다. 전시 규약이 그렇다 — 그램에는 시작시각과 끝시각이 찍히고,
    /// 주파수축에는 시작주파수와 끝주파수가 찍힌다. "0초부터 138초" 같은 상대값은 그램 한 장
    /// 안에서만 뜻이 통해서, 다른 자료와 맞대 보거나 원본 화면과 대조할 수가 없다.
    /// </summary>
    /// <param name="FreqStart">좌측 끝 주파수(Hz). null 이면 빈 번호로 표기.</param>
    /// <param name="FreqEnd">우측 끝 주파수(Hz).</param>
    /// <param name="TimeStart">아래쪽 끝(첫 프레임) 시각. null 이면 프레임 번호로 표기.</param>
    /// <param name="TimeEnd">위쪽 끝(마지막 프레임) 시각.</param>
    public sealed record GramAxes(
        double? FreqStart, double? FreqEnd, DateTime? TimeStart = null, DateTime? TimeEnd = null)
    {
        public bool HasFreq => FreqStart is { } a && FreqEnd is { } b && b > a;
        public bool HasTime => TimeStart is { } a && TimeEnd is { } b && b > a;
        public double SpanSec => HasTime ? (TimeEnd!.Value - TimeStart!.Value).TotalSeconds : 0;

        /// <summary>축 눈금 글자 형식 — 범위가 짧을수록 잘게 적는다.</summary>
        public string TimeFormat => SpanSec >= 3600 ? "HH:mm"
                                  : SpanSec >= 10 ? "HH:mm:ss"
                                  : "HH:mm:ss.f";
    }

    /// <summary>
    /// 히트맵 둘레에 눈금과 값을 그린다.
    ///
    /// 눈금 규칙은 정본(AAS Library_Gram/GramToBmp.cpp)을 그대로 따른다:
    ///   · 가로(주파수) — <b>큰 눈금 50px 마다 값 표기, 작은 눈금 5px</b>
    ///     (원본: step = 5 * 10 → 큰 눈금 / step = 5 → 작은 눈금, 값은 그 위치의 실제 주파수)
    ///     원본은 1px = 1빈 이라 50px = 50빈 이었다. 여기서는 축소해 그릴 수 있으므로
    ///     같은 <b>화면 간격</b>을 유지하고 값은 그 픽셀의 데이터 좌표에서 구한다 —
    ///     눈금이 촘촘해 보이거나 성겨 보이지 않게 하려는 것이 원본 규칙의 뜻이기 때문이다.
    ///   · 세로(시간) — 아래가 처음, 위로 갈수록 나중(현 솔루션 GramControl 규약).
    ///     원본 AAS 는 장시간 녹음이라 HH:MM 을 찍지만, 스니펫은 몇 초짜리라 전부 같은 값이 된다.
    ///     그래서 <b>시작으로부터의 초</b>로 찍는다. 길이를 모르면 프레임 번호로 찍는다.
    /// </summary>
    private static ImageSource WithAxes(ImageSource heat, int width, int height, int bins, int frames, GramAxes? ax)
    {
        try
        {
            // [NAIMS-ISSUE:GRAM-TINY] 셀 수가 적은 그램은 <정수배로 확대>해 그린다.
            //   AI 스펙트로그램은 5프레임 × 801빈 짜리라 1:1 로 그리면 세로 5px —
            //   눈금을 붙여 놔도 그림이 실선 한 줄로 보여 아무것도 확인할 수 없었다.
            //   보간은 하지 않는다(NearestNeighbor). 셀 하나가 사각형 하나로 커질 뿐이라
            //   없는 해상도가 생기지 않는다 — 현 솔루션 GramControl 의 업스케일 규약과 같다.
            int zx = Fit(width, 360, 1200), zy = Fit(height, 150, 420);
            int plotWidth = width * zx, plotHeight = height * zy;

            int totalW = AxLeft + plotWidth + AxRight, totalH = AxTop + plotHeight + AxBottom;
            var typeface = new Typeface("Segoe UI");
            // 그램 바탕 · 축 글자 = NAIMS2 디자인 표준 다크 GramBG(#1D1D1D) · GramFont(#929292)
            var tick = new Pen(new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x92)), 1);
            var axis = new Pen(new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x92)), 1);
            tick.Freeze(); axis.Freeze();
            var label = new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x92)); label.Freeze();
            var bg = new SolidColorBrush(Color.FromRgb(0x1d, 0x1d, 0x1d)); bg.Freeze();

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(bg, null, new Rect(0, 0, totalW, totalH));
                dc.DrawImage(heat, new Rect(AxLeft, AxTop, plotWidth, plotHeight));

                double x0 = AxLeft, y1 = AxTop + plotHeight;         // 플롯 좌하단
                dc.DrawLine(axis, new Point(x0, y1 + 2), new Point(x0 + plotWidth, y1 + 2));  // X 축선
                dc.DrawLine(axis, new Point(x0 - 2, AxTop), new Point(x0 - 2, y1));    // Y 축선

                var paint = new AxisPaint(typeface, tick, label);
                DrawFreqAxis(dc, paint, x0, y1, plotWidth, totalW, bins, ax);
                DrawTimeAxis(dc, paint, x0, y1, plotHeight, frames, ax);
            }

            var rtb = new RenderTargetBitmap(totalW, totalH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
        catch
        {
            return heat;   // 눈금은 곁들이는 것이다 — 실패했다고 그램을 못 보게 만들지 않는다
        }
    }

    /// <summary>눈금 · 글자 그리기 도구.</summary>
    private readonly record struct AxisPaint(Typeface Face, Pen Tick, Brush Label);

    /// <summary>가로축: 주파수(없으면 빈 번호). 작은 눈금 5px, 큰 눈금 50px + 값.</summary>
    private static void DrawFreqAxis(DrawingContext dc, AxisPaint p, double x0, double y1,
                                     int plotWidth, int totalW, int bins, GramAxes? ax)
    {
        for (int x = 0; x <= plotWidth; x += 5)
            dc.DrawLine(p.Tick, new Point(x0 + x, y1 + 2), new Point(x0 + x, y1 + 5));

        bool haveFreq = ax?.HasFreq == true;
        for (int x = 0; x <= plotWidth; x += 50)
        {
            dc.DrawLine(p.Tick, new Point(x0 + x, y1 + 2), new Point(x0 + x, y1 + 8));
            double t = plotWidth > 0 ? (double)x / plotWidth : 0;
            string text = haveFreq
                ? FormatHz(ax!.FreqStart!.Value + (ax.FreqEnd!.Value - ax.FreqStart.Value) * t)
                : ((int)(t * bins)).ToString();
            var ft = Text(text, p.Face, p.Label);
            double tx = Math.Min(totalW - ft.Width - 1, Math.Max(0, x0 + x - ft.Width / 2));
            dc.DrawText(ft, new Point(tx, y1 + 9));
        }
        dc.DrawText(Text(haveFreq ? "Hz" : "빈", p.Face, p.Label, 9), new Point(totalW - 22, y1 + 9));
    }

    /// <summary>세로축: 시간(아래가 처음 — 시작시각 ~ 끝시각, 없으면 프레임 번호).</summary>
    private static void DrawTimeAxis(DrawingContext dc, AxisPaint p, double x0, double y1,
                                     int plotHeight, int frames, GramAxes? ax)
    {
        bool haveTime = ax?.HasTime == true;
        string tfmt = ax?.TimeFormat ?? "HH:mm:ss";
        int step = NiceStepPx(plotHeight, 40);
        for (int y = 0; y <= plotHeight; y += step)
        {
            double py = y1 - y;                                          // 아래에서 위로
            dc.DrawLine(p.Tick, new Point(x0 - 6, py), new Point(x0 - 2, py));
            double t = plotHeight > 0 ? (double)y / plotHeight : 0;
            string text = haveTime
                ? ax!.TimeStart!.Value.AddSeconds(ax.SpanSec * t).ToString(tfmt)
                : ((int)(t * frames)).ToString();
            var ft = Text(text, p.Face, p.Label, haveTime ? 9.5 : 10);
            dc.DrawText(ft, new Point(Math.Max(0, x0 - 8 - ft.Width), py - ft.Height / 2));
        }
        dc.DrawText(Text(haveTime ? "시각" : "프레임", p.Face, p.Label, 9), new Point(2, AxTop - 1));
    }

    /// <summary>길이 n 을 최소 min 이상으로 키우는 정수 배율(최대 max 를 넘지 않는다). 축소는 하지 않는다.</summary>
    private static int Fit(int n, int min, int max)
    {
        if (n <= 0) return 1;
        int z = Math.Max(1, (int)Math.Ceiling((double)min / n));
        while (z > 1 && n * z > max) z--;
        return Math.Max(1, z);
    }

    private static FormattedText Text(string s, Typeface tf, Brush b, double size = 10) =>
        new(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight, tf, size, b, 96);

    /// <summary>축 길이 height 안에서 목표 간격(px)에 가장 가까운 정수 간격.</summary>
    private static int NiceStepPx(int height, int target)
    {
        if (height <= target) return Math.Max(1, height);
        int n = Math.Max(1, (int)Math.Round((double)height / target));
        return Math.Max(1, height / n);
    }

    /// <summary>축 범위를 캡션에 적는다 — 눈금을 못 읽는 상황에서도 값이 남아야 한다.</summary>
    private static string RangeText(GramAxes ax)
    {
        var parts = new List<string>();
        parts.Add(ax.HasFreq
            ? $"주파수 {FormatHz(ax.FreqStart!.Value)}~{FormatHz(ax.FreqEnd!.Value)}Hz"
            : "주파수 미상(빈 번호로 표기)");
        parts.Add(ax.HasTime
            ? $"시각 {ax.TimeStart:HH:mm:ss.fff}~{ax.TimeEnd:HH:mm:ss.fff}"
            : "시각 미상(프레임 번호로 표기)");
        return string.Join(" · ", parts);
    }

    private static string FormatHz(double hz) =>
        Math.Abs(hz) >= 1000 ? (hz / 1000).ToString("0.##") + "k"
        : Math.Abs(hz) >= 10 ? hz.ToString("0")
        : hz.ToString("0.##");

    /// <summary>파형에 가로=시간(초) · 세로=진폭(-1~1) 눈금을 두른다.</summary>
    /// <param name="startTime">
    /// 절대 시작 시각. WAV(BWF)에도 bext 시각이 있지만 레거시 파일마다 채워진 정도가 달라
    /// <b>DB 행의 시각</b>을 정본으로 쓴다 — 그램 축과 같은 값을 써야 둘을 겹쳐 볼 수 있다.
    /// 없으면 종전대로 0 부터의 초로 찍는다.
    /// </param>
    private static ImageSource WithWaveAxes(ImageSource wave, int width, int height, double durationSec,
                                            DateTime? startTime = null)
    {
        try
        {
            int totalW = AxLeft + width + AxRight, totalH = AxTop + height + AxBottom;
            var typeface = new Typeface("Segoe UI");
            // 그램 바탕 · 축 글자 = NAIMS2 디자인 표준 다크 GramBG(#1D1D1D) · GramFont(#929292)
            var tick = new Pen(new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x92)), 1);
            var axis = new Pen(new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x92)), 1);
            tick.Freeze(); axis.Freeze();
            var label = new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x92)); label.Freeze();
            var bg = new SolidColorBrush(Color.FromRgb(0x1d, 0x1d, 0x1d)); bg.Freeze();

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(bg, null, new Rect(0, 0, totalW, totalH));
                dc.DrawImage(wave, new Rect(AxLeft, AxTop, width, height));

                double x0 = AxLeft, y1 = AxTop + height;
                dc.DrawLine(axis, new Point(x0, y1 + 2), new Point(x0 + width, y1 + 2));
                dc.DrawLine(axis, new Point(x0 - 2, AxTop), new Point(x0 - 2, y1));

                for (int x = 0; x <= width; x += 5)
                    dc.DrawLine(tick, new Point(x0 + x, y1 + 2), new Point(x0 + x, y1 + 5));
                bool haveSec = durationSec > 0;
                bool haveAbs = haveSec && startTime is { } st0 && st0 != default;
                string wfmt = durationSec >= 3600 ? "HH:mm" : durationSec >= 10 ? "HH:mm:ss" : "HH:mm:ss.f";
                for (int x = 0; x <= width; x += 50)
                {
                    dc.DrawLine(tick, new Point(x0 + x, y1 + 2), new Point(x0 + x, y1 + 8));
                    double t = width > 0 ? (double)x / width : 0;
                    string txt = haveAbs ? startTime!.Value.AddSeconds(durationSec * t).ToString(wfmt)
                               : haveSec ? FormatSec(durationSec * t)
                               : ((int)(t * width)).ToString();
                    var ft = Text(txt, typeface, label, haveAbs ? 9.0 : 10.0);
                    double tx = Math.Min(totalW - ft.Width - 1, Math.Max(0, x0 + x - ft.Width / 2));
                    dc.DrawText(ft, new Point(tx, y1 + 9));
                }
                dc.DrawText(Text(haveAbs ? "시각" : haveSec ? "초" : "px", typeface, label, 9), new Point(totalW - 26, y1 + 9));

                // 진폭은 -1 / 0 / +1 세 칸이면 충분하다 — 더 찍어도 읽을 것이 없다.
                foreach (var (v, y) in new[] { (1.0, AxTop), (0.0, AxTop + height / 2.0), (-1.0, (double)y1) })
                {
                    dc.DrawLine(tick, new Point(x0 - 6, y), new Point(x0 - 2, y));
                    var ft = Text(v.ToString("+0;-0;0"), typeface, label);
                    dc.DrawText(ft, new Point(Math.Max(0, x0 - 8 - ft.Width), y - ft.Height / 2));
                }
            }

            var rtb = new RenderTargetBitmap(totalW, totalH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
        catch { return wave; }
    }

    private static string FormatSec(double sec) =>
        sec >= 100 ? sec.ToString("0")
        : sec >= 10 ? sec.ToString("0.#")
        : sec.ToString("0.##");

    private static byte[] NewCanvas(int w, int h, out int stride)
    {
        stride = w * 4;
        var px = new byte[stride * h];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 20; px[i + 1] = 20; px[i + 2] = 26; px[i + 3] = 255; }
        return px;
    }

    private static void SetPx(byte[] px, int stride, int x, int y, byte r, byte g, byte b)
    {
        int o = y * stride + x * 4;
        if (o < 0 || o + 3 >= px.Length) return;
        px[o] = b; px[o + 1] = g; px[o + 2] = r; px[o + 3] = 255;
    }

    private static BitmapSource ToBitmap(byte[] px, int w, int h, int stride)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        bmp.Freeze();
        return bmp;
    }
}
