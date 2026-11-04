using System.IO;
using RawCollectMigrator.Features.ExtractRaw.Models;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>디렉터리를 훑어 협대역/단주기 발췌 항목 목록을 산출하는 스캐너.</summary>
public static class ExtractScanner
{
    /// <summary>rootPath 바로 아래 각 하위 폴더를 협대역 항목으로 스캔해 이름순 정렬 반환.</summary>
    public static List<ExtractItem> ScanNarrowBand(string rootPath)
    {
        var list = new List<ExtractItem>();
        if (!Directory.Exists(rootPath)) return list;

        foreach (var dir in Directory.EnumerateDirectories(rootPath))
        {
            try { list.Add(ScanOneNb(dir)); }
            catch { }
        }
        return list.OrderBy(x => x.ItemName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>rootPath 하위 전체에서 *.sd 폴더를 찾아 단주기 항목으로 스캔해 이름순 정렬 반환.</summary>
    public static List<ExtractItem> ScanShortPeriod(string rootPath)
    {
        var list = new List<ExtractItem>();
        if (!Directory.Exists(rootPath)) return list;

        IEnumerable<string> sdDirs;
        try { sdDirs = Directory.EnumerateDirectories(rootPath, "*.sd", SearchOption.AllDirectories); }
        catch { return list; }

        foreach (var dir in sdDirs)
        {
            try { list.Add(ScanOneSd(dir)); }
            catch { }
        }
        return list.OrderBy(x => x.ItemName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>협대역 폴더 하나를 스캔해 ExtractItem 생성(WAV·alg 탐지, 완비 시 기본 선택).</summary>
    private static ExtractItem ScanOneNb(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        var wavs = FindNarrowBandWavs(dir);
        long wavBytes = 0;
        foreach (var w in wavs) { try { wavBytes += new FileInfo(w).Length; } catch { } }

        var (algPath, hasAlg) = FindFirst(dir, "보조정보.alg");
        var dmfPath = Infrastructure.DmfParser.FindForItem(dir);
        var dmf = Infrastructure.DmfParser.TryParse(dmfPath);
        DateTime lw = TryGetLw(dir);

        var row = new ExtractItem
        {
            ItemPath = dir,
            ItemName = name,
            Kind = ExtractKind.NarrowBand,
            WavPaths = wavs,
            WavCount = wavs.Length,
            WavTotalBytes = wavBytes,
            HasAlg = hasAlg,
            AlgPath = algPath,
            HasDmf = dmf != null,
            DmfPath = dmfPath,
            Dmf = dmf,
            LastWriteTime = lw,
        };
        row.IsSelected = row.IsReady;   // 이관 가능한 항목만 기본 체크
        return row;
    }

    /// <summary>단주기 *.sd 폴더 하나를 스캔해 ExtractItem 생성(WAV·SPS·LST·alg 탐지 및 인덱스 건수 산정).</summary>
    private static ExtractItem ScanOneSd(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        string[] wavs;
        try
        {
            wavs = Directory.EnumerateFiles(dir, "Signal_*.wav", SearchOption.AllDirectories)
                            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                            .ToArray();
        }
        catch { wavs = Array.Empty<string>(); }

        long wavBytes = 0;
        foreach (var w in wavs) { try { wavBytes += new FileInfo(w).Length; } catch { } }

        var (sps, hasSps) = FindFirst(dir, "SPSlist.txt");
        var (evt, hasEvt) = FindFirst(dir, "이벤트리스트.lst");
        var (alg, hasAlg) = FindFirst(dir, "보조정보.alg");
        var dmfPath = Infrastructure.DmfParser.FindForItem(dir);
        var dmf = Infrastructure.DmfParser.TryParse(dmfPath);

        var stats = SdIndexParser.Count(sps, evt);

        DateTime lw = TryGetLw(dir);

        var row = new ExtractItem
        {
            ItemPath = dir,
            ItemName = name,
            Kind = ExtractKind.ShortPeriod,
            WavPaths = wavs,
            WavCount = wavs.Length,
            WavTotalBytes = wavBytes,
            HasSpsList = hasSps,
            SpsListPath = sps,
            HasEventList = hasEvt,
            EventListPath = evt,
            HasAlg = hasAlg,
            AlgPath = alg,
            HasDmf = dmf != null,
            DmfPath = dmfPath,
            Dmf = dmf,
            SpsEventCount = stats.SpsEventCount,
            LstEventCount = stats.LstEventLineCount,
            LstSegmentCount = stats.LstSegmentLineCount,
            LastWriteTime = lw,
        };
        row.IsSelected = row.IsReady;
        return row;
    }

    /// <summary>협대역 원음 WAV 1개를 탐색(Signal.wav 우선 → 최상위 임의 wav → 하위 임의 wav 순).</summary>
    private static string[] FindNarrowBandWavs(string dir)
    {
        try
        {
            var top = Directory.EnumerateFiles(dir, "Signal.wav", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (top != null) return new[] { top };
            var anyTop = Directory.EnumerateFiles(dir, "*.wav", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (anyTop != null) return new[] { anyTop };
            var anyDeep = Directory.EnumerateFiles(dir, "*.wav", SearchOption.AllDirectories).FirstOrDefault();
            return anyDeep != null ? new[] { anyDeep } : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>지정 파일명을 최상위 우선, 없으면 하위 전체에서 탐색해 (경로, 존재여부) 반환.</summary>
    private static (string? path, bool exists) FindFirst(string dir, string fileName)
    {
        try
        {
            var top = Path.Combine(dir, fileName);
            if (File.Exists(top)) return (top, true);
            var deep = Directory.EnumerateFiles(dir, fileName, SearchOption.AllDirectories).FirstOrDefault();
            return deep != null ? (deep, true) : (null, false);
        }
        catch { return (null, false); }
    }

    /// <summary>폴더 최종 수정 시각 조회(실패 시 DateTime.MinValue).</summary>
    private static DateTime TryGetLw(string dir)
    {
        try { return Directory.GetLastWriteTime(dir); }
        catch { return DateTime.MinValue; }
    }
}
