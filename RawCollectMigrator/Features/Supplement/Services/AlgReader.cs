using System.IO;
using System.Text;
using RawCollectMigrator.Features.Supplement.Models;

namespace RawCollectMigrator.Features.Supplement.Services;

/// <summary>
/// 보조정보.alg 파서 (전체 구조).
/// Main 프로젝트 Features/Supplement/AlgReader.cs 이식 — 서브프로그램용.
/// CP949(EUC-KR) 고정폭 필드를 순차 읽고 세트 배열을 파싱.
/// </summary>
public static class AlgReader
{
    static AlgReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static SupplementSheet? TryRead(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try { return Read(filePath); }
        catch { return null; }
    }

    public static SupplementSheet Read(string filePath, Encoding? enc = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException(filePath);
        enc ??= Encoding.GetEncoding(949);

        using var sr = new StreamReader(filePath, enc, detectEncodingFromByteOrderMarks: true);
        var c = new AlgCursor(sr.BaseStream, enc);

        var sheet = new SupplementSheet();
        sheet.MissionInfo = ReadMissionInfo(c);
        c.NewLine(); // 개행

        ReadRecmedia(c, sheet);

        // SetCount
        sheet.SetCount = c.Int();
        c.NewLine();

        // 세트별 구역은 구역 단위로 세트 수만큼 반복된다(항해해상 전부 → 소음 전부 → …).
        for (int i = 0; i < sheet.SetCount; i++) sheet.NaviSeaInfos.Add(ReadNaviSeaInfo(c, i));
        for (int i = 0; i < sheet.SetCount; i++) sheet.NoiseInfos.Add(ReadNoiseInfo(c, i));
        for (int i = 0; i < sheet.SetCount; i++) sheet.TargetInfos.Add(ReadTargetInfo(c, i));
        for (int i = 0; i < sheet.SetCount; i++) sheet.NbDetectionInfos.Add(ReadNbDetectionInfo(c, i));

        return sheet;
    }

    private static SupplementMissionInfo ReadMissionInfo(AlgCursor c) => new()
    {
        DetPlatform    = c.Text(30),
        DetVesselClass = c.Text(20),
        DetVesselName  = c.Text(20),
        MissionDateFr  = c.Text(8),
        MissionDateTo  = c.Text(8),
        MissionSeaArea = c.Text(20),
        MissionSummary = c.Text(80),
        MissionComment = c.Text(80),
    };

    private static void ReadRecmedia(AlgCursor c, SupplementSheet sheet)
    {
        int recmediaCount = c.Int();
        c.NewLine();
        for (int i = 0; i < recmediaCount; i++)
        {
            var rm = new SupplementRecmedia { Index = i + 1, RecordCount = c.Int() };
            c.NewLine();
            for (int j = 0; j < rm.RecordCount; j++)
            {
                rm.Records.Add(new SupplementRecord
                {
                    RecmediaIndex = i + 1,
                    Index = j + 1,
                    RecordTimeFr = c.Text(14),
                    RecordTimeTo = c.Text(14),
                    RecordComment = c.Text(80),
                });
                c.NewLine();
            }
            sheet.Recmedia.Add(rm);
        }
    }

    private static SupplementNaviSeaInfo ReadNaviSeaInfo(AlgCursor c, int i)
    {
        var n = new SupplementNaviSeaInfo
        {
            SetIndex   = i + 1,
            DetDate    = c.Text(8),
            DetTime    = c.Text(8),
            Depth      = c.Int(),
            TADepth    = c.Int(),
            Latitude   = c.Double(),
            Longitude  = c.Double(),
            DetPath    = c.Text(10),
            Speed      = c.Double(),
            Situation  = c.Text(10),
            WaveHeight = c.Double(),
            RgnDepth   = c.Double(),
        };
        c.NewLine();

        n.TemperatureCount = c.Int();
        c.NewLine();
        for (int j = 0; j < n.TemperatureCount; j++)
        {
            n.Temperatures.Add(new SupplementTemperature
            {
                SetIndex = i + 1,
                Index = j + 1,
                Depth = c.Double(),
                Temperature = c.Double(),
                Sonic = c.Double(),
                Salt = c.Double(),
                GradeDepth = c.Double(),
                Comment = c.Text(80),
            });
            c.NewLine();
        }
        return n;
    }

    private static SupplementNoiseInfo ReadNoiseInfo(AlgCursor c, int i)
    {
        var ni = new SupplementNoiseInfo { SetIndex = i + 1, MachineCount = c.Int() };
        c.NewLine();
        for (int j = 0; j < ni.MachineCount; j++)
        {
            ni.Machines.Add(new SupplementMachine
            {
                SetIndex = i + 1,
                Index = j + 1,
                MachineName = c.Text(20),
                RunTimeFr = c.Text(14),
                RunTimeTo = c.Text(14),
                OccurenceFreq = c.Double(),
                Comment = c.Text(80),
            });
            c.NewLine();
        }
        return ni;
    }

    private static SupplementTargetInfo ReadTargetInfo(AlgCursor c, int i)
    {
        var ti = new SupplementTargetInfo { SetIndex = i + 1, TargetCount = c.Int() };
        c.NewLine();
        for (int j = 0; j < ti.TargetCount; j++)
        {
            ti.Targets.Add(new SupplementTarget
            {
                SetIndex = i + 1,
                TargetNumber = c.Int(),
                ContactRecTimeFr = c.Text(14),
                ContactRecTimeTo = c.Text(14),
                ClassifyMethod = c.Text(10),
                DetSonar = c.Text(20),
                Sensitivity = c.Text(10),
                Preamplifier = c.Text(10),
                AGC = c.Text(10),
                RecmediaNumber = c.Text(10),
                AFTFWD = c.Text(5),
                TrackChannel = c.Text(5),
                RawsignalNumber = c.Text(10),
                RawsignalName = c.Text(80),
                FrequencyBand = c.Double(),
                SampleRate = c.Double(),
                Nation = c.Text(20),
                TargetType = c.Text(10),
                TargetClass = c.Text(20),
                TargetName = c.Text(20),
                NaviMode = c.Text(10),
                TargetDistance = c.Double(),
                TargetSpeed = c.Double(),
                EngineType = c.Text(10),
                DetsignalType = c.Text(5),
            });
            c.NewLine();
        }
        return ti;
    }

    private static SupplementNbDetectionInfo ReadNbDetectionInfo(AlgCursor c, int i)
    {
        var nbi = new SupplementNbDetectionInfo { SetIndex = i + 1, NbDetinfoCount = c.Int() };
        c.NewLine();
        for (int j = 0; j < nbi.NbDetinfoCount; j++)
            nbi.NbDetections.Add(ReadNbDetection(c, i));
        return nbi;
    }

    private static SupplementNbDetection ReadNbDetection(AlgCursor c, int i)
    {
        var d = new SupplementNbDetection
        {
            SetIndex = i + 1,
            TargetNumber = c.Int(),
            DetTimeFr = c.Text(14),
            DetTimeTo = c.Text(14),
            DetVesselClass = c.Text(20),
            DetVesselName = c.Text(20),
            TargetClassify = c.Text(10),
            Distance = c.Double(),
            Speed = c.Double(),
            AnalysisResultFile = c.Text(80),

            FeatureFreq = c.Double(),
            SuperiorFreq = c.Double(),
            CylinderCount = c.Int(),
            BR = c.Double(),
            PSR = c.Double(),
            PSRPM = c.Double(),
            TSR = c.Double(),
            CFR = c.Double(),
            CSR = c.Double(),
            EFR = c.Double(),
            ERPM = c.Double(),
            Machine = c.Text(20),
            SWATH = c.Double(),
            OddSignal = c.Text(20),
            LP = c.Double(),
            Pitch = c.Double(),
            DetSide = c.Text(10),
            Comment = c.Text(80),
        };
        c.NewLine();

        d.IndexCount = c.Int();
        c.NewLine();

        for (int k = 0; k < d.IndexCount; k++)
        {
            d.Indices.Add(new SupplementNbIndex
            {
                SetIndex = i + 1,
                TargetNumber = d.TargetNumber,
                Index = c.Int(),
                CenterFreq = c.Double(),
                NormalFreq = c.Double(),
                Harmonic = c.Int(),
                NoiseSrc = c.Text(20),
            });
            c.NewLine();
        }
        return d;
    }

    /// <summary>.alg 고정폭 필드 순차 판독 커서. 파일 끝이면 EndOfStreamException.</summary>
    private sealed class AlgCursor
    {
        private readonly Stream _stream;
        private readonly Encoding _enc;

        public AlgCursor(Stream stream, Encoding enc)
        {
            _stream = stream;
            _enc = enc;
        }

        public byte[] Bytes(int length)
        {
            var buffer = new byte[length];
            int read = _stream.Read(buffer, 0, length);
            if (read <= 0) throw new EndOfStreamException("Unexpected EOF while reading .alg");
            if (read < length) Array.Resize(ref buffer, read);
            return buffer;
        }

        /// <summary>고정폭 문자열(앞뒤 공백 제거).</summary>
        public string Text(int length) => _enc.GetString(Bytes(length)).Trim();

        /// <summary>8바이트 정수 텍스트. 못 읽으면 0.</summary>
        public int Int() => int.TryParse(Text(8), out var r) ? r : 0;

        /// <summary>16바이트 실수 텍스트. 못 읽으면 0.</summary>
        public double Double() => double.TryParse(Text(16), out var r) ? r : 0.0;

        /// <summary>레코드 끝 개행(2바이트)을 건너뛴다.</summary>
        public void NewLine() => Bytes(2);
    }
}
