using System.IO;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 레거시 .grm(그램/스펙트로그램) 파일을 분석해 화면에 늘어놓을 결과 줄을 만든다.
/// 파일 정보 · 포맷 판별(R8 66B 헤더 vs 레거시) · R8 공통헤더 필드 · 레거시 헤더 상세 · 진폭 통계,
/// 레거시면 R8 66B 변환 시험과 왕복 검증, 그리고 앞부분 헥스 덤프.
/// 원본 파일은 읽기만 한다.
/// </summary>
public static class GramInspectionReport
{
    // 결과 줄의 상태 글자색 — NAIMS2 디자인 표준 다크 상태색(Themes/Naims2.Colors.xaml 의 W2.Status*Text 와 같은 값).
    private const string Red = "#FF7B7B";     // W2.StatusRedOrangeText.FF7B7B
    private const string Green = "#3CCFB4";   // W2.StatusTealText.3CCFB4
    private const string Orange = "#FF9900";  // W2.StatusOrangeText.FF9900

    /// <summary>분석 결과 줄. 경로가 비었거나 파일이 없거나 분석이 실패하면 오류 한 줄.</summary>
    public static List<InspectionLine> Build(string path)
    {
        var lines = new List<InspectionLine>();
        if (string.IsNullOrEmpty(path))
            return new() { InspectionLine.Message("❌ 파일 경로가 비어 있습니다.", Red) };
        if (!File.Exists(path))
            return new() { InspectionLine.Message("❌ 파일을 찾을 수 없습니다:\n  " + path, Red) };

        GramConverter.GramInspection insp;
        try { insp = GramConverter.Inspect(path); }
        catch (Exception ex)
        {
            return new() { InspectionLine.Message("❌ 분석 중 오류: " + ex.Message, Red) };
        }

        AddFileInfo(lines, insp);
        if (insp.Header != null) AddR8Header(lines, insp);

        // ── 레거시 헤더 상세 ──
        var lg = insp.Legacy;
        if (lg is { Ok: true } && lg.Kind != LegacyGrmKind.R8)
        {
            AddLegacyHeader(lines, lg);
            AddAmplitudeStats(lines, lg);
            AddR8Conversion(lines, insp, lg);
        }

        lines.Add(InspectionLine.Section("🔬 원본 앞 128B 헥스 덤프"));
        lines.Add(InspectionLine.Mono(BuildHexDump(path, 128)));
        return lines;
    }

    private static void AddFileInfo(List<InspectionLine> lines, GramConverter.GramInspection insp)
    {
        var color = insp.IsR8Header ? Green : Orange;
        lines.Add(InspectionLine.Section("📄 파일 정보"));
        lines.Add(InspectionLine.Kv("경로", insp.FilePath));
        lines.Add(InspectionLine.Kv("크기", $"{insp.FileSize:N0} bytes ({insp.FileSize / 1024.0 / 1024:F2} MB)"));

        lines.Add(InspectionLine.Section("🏷️ 포맷 판별"));
        lines.Add(InspectionLine.Message(
            insp.IsR8Header ? "✓ 신규 R8 66B 헤더" : "◇ 레거시 포맷 (R8 변환 대상)", color));
        lines.Add(InspectionLine.Kv("진단", insp.Diagnostic));
    }

    private static void AddR8Header(List<InspectionLine> lines, GramConverter.GramInspection insp)
    {
        var h = insp.Header!;
        lines.Add(InspectionLine.Section("📐 R8 공통헤더 필드"));
        lines.Add(InspectionLine.Kv("GramType",      h.GramType));
        lines.Add(InspectionLine.Kv("StartTime",     h.StartTime == DateTime.MinValue ? "(비정상)" : h.StartTime.ToString("yyyy-MM-dd HH:mm:ss.fff")));
        lines.Add(InspectionLine.Kv("EndTime",       h.EndTime   == DateTime.MinValue ? "(비정상)" : h.EndTime.ToString("yyyy-MM-dd HH:mm:ss.fff")));
        lines.Add(InspectionLine.Kv("FrameCount",    h.FrameCount.ToString("N0")));
        lines.Add(InspectionLine.Kv("IntegralTime",  $"{h.IntegralTime:F4} s"));
        lines.Add(InspectionLine.Kv("BinResolution", $"{h.BinResolution:F4} Hz/bin"));
        lines.Add(InspectionLine.Kv("StartFreq",     $"{h.StartFreq:F2} Hz"));
        lines.Add(InspectionLine.Kv("EndFreq",       $"{h.EndFreq:F2} Hz"));
        lines.Add(InspectionLine.Kv("IntervalSec",   $"{h.IntervalSec:F6} s"));
        lines.Add(InspectionLine.Kv("추정 BinCount", insp.EstimatedBinCount.ToString("N0")));
    }

    private static void AddLegacyHeader(List<InspectionLine> lines, LegacyGrm lg)
    {
        lines.Add(InspectionLine.Section("📐 레거시 헤더 필드"));
        lines.Add(InspectionLine.Kv("포맷",      lg.KindText));
        lines.Add(InspectionLine.Kv("헤더 크기", $"{lg.HeaderSize} B"));
        if (!string.IsNullOrEmpty(lg.GramTag))
            lines.Add(InspectionLine.Kv("그램 태그", $"'{lg.GramTag}'  → R8 '{GramConverter.ToR8Tag(lg)}'"));
        if (lg.DetDate is { } d)
            lines.Add(InspectionLine.Kv("탐지일자", d.ToString("yyyy-MM-dd")));
        lines.Add(InspectionLine.Kv("StartTime",   $"{lg.StartTimeMs:N0} ms"));
        lines.Add(InspectionLine.Kv("EndTime",     $"{lg.EndTimeMs:N0} ms"));
        lines.Add(InspectionLine.Kv("주파수 범위", $"{lg.StartFreq:F2} ~ {lg.EndFreq:F2} Hz"));
        lines.Add(InspectionLine.Kv("Resolution",  $"{lg.Resolution:F4} Hz/bin"));
        lines.Add(InspectionLine.Kv("FrameCount",  lg.FrameCount.ToString("N0")));
        lines.Add(InspectionLine.Kv("BinCount",    lg.BinCount.ToString("N0")));
        AddOptionalLegacyFields(lines, lg);
        lines.Add(InspectionLine.Kv("ALI 블록", lg.Ali == null ? "없음" : $"{lg.Ali.Length:N0} B"));
    }

    private static void AddOptionalLegacyFields(List<InspectionLine> lines, LegacyGrm lg)
    {
        if (lg.IntegralTime != 0) lines.Add(InspectionLine.Kv("IntegralTime", $"{lg.IntegralTime:F4} s"));
        if (lg.UpdateTime   != 0) lines.Add(InspectionLine.Kv("UpdateTime",   $"{lg.UpdateTime:F4} s"));
        if (!string.IsNullOrEmpty(lg.Comment))              lines.Add(InspectionLine.Kv("Comment", lg.Comment));
        if (!string.IsNullOrEmpty(lg.AudioSnippetFileName)) lines.Add(InspectionLine.Kv("음원 파일", lg.AudioSnippetFileName));
        if (!string.IsNullOrEmpty(lg.DetSonar))             lines.Add(InspectionLine.Kv("탐지 소나", lg.DetSonar));
        if (lg.EventId != 0)                                lines.Add(InspectionLine.Kv("EventID", lg.EventId.ToString()));
    }

    /// <summary>
    /// 진폭 통계 — 역산이 제대로 됐는지 눈으로 확인.
    /// 그램 종류마다 값 영역이 다르므로 무엇을 보고 있는지 함께 적는다.
    /// </summary>
    private static void AddAmplitudeStats(List<InspectionLine> lines, LegacyGrm lg)
    {
        if (lg.Amplitude.Length == 0) return;

        float min = float.MaxValue, max = float.MinValue;
        double sum = 0;
        foreach (var v in lg.Amplitude)
        {
            if (v < min) min = v;
            if (v > max) max = v;
            sum += v;
        }

        var (label, note) = lg.Kind switch
        {
            LegacyGrmKind.NbSnippet =>
                ("진폭(선형)", $"10^((BYTE−{lg.UsedBScale:0.##})/{lg.UsedAScale:0.##})"),
            LegacyGrmKind.AiSnippet =>
                ("진폭(상대 dB)", "(32·(BYTE÷4)+15.5)/255×18−12  · 원본이 8단계뿐"),
            LegacyGrmKind.RawFloat =>
                ("진폭(원본 float)", "값 영역 미확정 — 변환 없음"),
            _ => ("진폭", "변환 없음"),
        };

        lines.Add(InspectionLine.Kv(label,
            $"min {min:G6}  ·  avg {sum / lg.Amplitude.Length:G6}  ·  max {max:G6}   ({note})"));
        if (!string.IsNullOrEmpty(lg.ScaleSource))
            lines.Add(InspectionLine.Kv("스케일 출처", lg.ScaleSource));
    }

    /// <summary>R8 66B 변환 시험 + 변환 결과를 다시 읽는 왕복 검증 + 결과 앞 96B.</summary>
    private static void AddR8Conversion(List<InspectionLine> lines, GramConverter.GramInspection insp, LegacyGrm lg)
    {
        lines.Add(InspectionLine.Section("🔄 R8 66B 변환 시험"));
        var conv = GramConverter.ToR8(lg);
        if (!conv.Ok)
        {
            lines.Add(InspectionLine.Message("✗ " + conv.Message, Orange));
            return;
        }

        lines.Add(InspectionLine.Message("✓ 변환 성공", Green));
        lines.Add(InspectionLine.Kv("결과", conv.Message));
        lines.Add(InspectionLine.Kv("크기 변화",
            $"{insp.FileSize:N0} B → {conv.Data.Length:N0} B  (BYTE→float 4배 + 프레임 TIMESTAMP)"));

        var back = GramHeader66.TryRead(conv.Data);
        if (back != null)
        {
            lines.Add(InspectionLine.Kv("왕복 검증",
                $"태그 '{back.GramType}' · 프레임 {back.FrameCount:N0} · " +
                $"{back.StartFreq:F1}~{back.EndFreq:F1} Hz · {back.BinResolution:F4} Hz/bin"));
            lines.Add(InspectionLine.Kv("시각",
                $"{back.StartTime:yyyy-MM-dd HH:mm:ss.fff} ~ {back.EndTime:HH:mm:ss.fff}"));
        }

        lines.Add(InspectionLine.Section("🔬 변환 결과 앞 96B"));
        lines.Add(InspectionLine.Mono(HexDump(conv.Data, 96)));
    }

    private static string BuildHexDump(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buf = new byte[Math.Min(maxBytes, (int)Math.Min(fs.Length, maxBytes))];
            int read = fs.Read(buf, 0, buf.Length);
            return HexDump(buf, read);
        }
        catch (Exception ex) { return "(헥스 덤프 실패: " + ex.Message + ")"; }
    }

    private static string HexDump(byte[] buf, int count)
    {
        int read = Math.Min(count, buf.Length);
        var sb = new StringBuilder();
        for (int i = 0; i < read; i += 16)
        {
            sb.AppendFormat("{0:X4}  ", i);
            for (int j = 0; j < 16; j++)
            {
                if (i + j < read) sb.AppendFormat("{0:X2} ", buf[i + j]);
                else sb.Append("   ");
            }
            sb.Append(" | ");
            for (int j = 0; j < 16 && i + j < read; j++)
            {
                byte b = buf[i + j];
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
