using System.IO;
using RawCollectMigrator.Features.Naims1Files.Models;
using RawCollectMigrator.Features.Naims1Files.Parsers;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// NAIMS1 실자료로 판독기를 확인한다. 자료는 저장소에 넣지 않는다 —
/// 환경변수 NAIMS1_REF_ROOT(기본 D:\NAIMS1_Ref, 참고자료 번들)에 있을 때만 돌고, 없으면 건너뛴다.
/// </summary>
public sealed class Naims1SampleTests
{
    private static string DataRoot => Path.Combine(
        Environment.GetEnvironmentVariable("NAIMS1_REF_ROOT") ?? @"D:\NAIMS1_Ref", "D드라이브 루트에 복사", "USPASK_DATA");

    private static string NbResultDir => Path.Combine(DataRoot, "협대역원음자료", "ISUSTCIS_20201202085126_01_000_001.nb", "APU1");

    private static string Require(string path)
    {
        Skip.IfNot(File.Exists(path), "NAIMS1 실자료 없음 — " + path);
        return path;
    }

    [SkippableFact]
    public void NbFea_FileLengthMatchesRecordLayout()
    {
        var path = Require(Path.Combine(NbResultDir, "nb_식별결과.fea"));

        var info = NbResultReader.ReadFeatures(path);

        // 헤더 186 + 개수 8 + 레코드 891 — 줄마다 CRLF
        Assert.Equal(186 + 2 + 8 + 2 + info.Count * (891 + 2), new FileInfo(path).Length);
        Assert.Equal(info.Count, info.Features.Count);
        Assert.All(info.Features, f => Assert.True(f.EndFreq >= f.StartFreq));
        // 특징 번호는 차례대로가 아니다(실자료 4 · 5 · 3) — 양수이고 겹치지 않는다.
        Assert.All(info.Features, f => Assert.True(f.FeatureNumber > 0));
        Assert.Equal(info.Count, info.Features.Select(f => f.FeatureNumber).Distinct().Count());
    }

    [SkippableFact]
    public void NbCla_FileLengthMatchesRecordLayout()
    {
        var path = Require(Path.Combine(NbResultDir, "nb_식별결과.cla"));

        var r = NbResultReader.ReadClassification(path);

        // 헤더 206 + 개수 8 + 레코드 352 — 줄마다 CRLF
        Assert.Equal(206 + 2 + 8 + 2 + r.Count * (352 + 2), new FileInfo(path).Length);
        Assert.Equal(r.Count, r.Hypotheses.Count);
        Assert.NotEqual("", r.Header.RawAcousticDataFileName);
    }

    [SkippableFact]
    public void NbSet_AllSamplesParse()
    {
        var dir = Path.Combine(DataRoot, "협대역원음자료");
        Skip.IfNot(Directory.Exists(dir), "NAIMS1 실자료 없음 — " + dir);
        var files = Directory.GetFiles(dir, "정밀신호처리파라미터.set", SearchOption.AllDirectories);
        Skip.If(files.Length == 0, "정밀신호처리파라미터.set 없음");

        foreach (var f in files)
        {
            var p = NbParameterSetReader.Read(f);
            Assert.True(p.SamplingFreq > 0, f);
            Assert.Equal(4096, p.FftSizeEffective);
            Assert.NotEqual(NbWindowKind.Unknown, p.WindowKind);
            Assert.Equal(p.VernierParameters.Count, p.DemonParameters.Count);
        }
    }

    [SkippableFact]
    public void DetectDat_AllSamplesAreFloat32Arrays()
    {
        var dir = Path.Combine(DataRoot, "수집원음신호");
        Skip.IfNot(Directory.Exists(dir), "NAIMS1 실자료 없음 — " + dir);
        var files = Directory.GetFiles(dir, "*_Detect.dat", SearchOption.AllDirectories);
        Skip.If(files.Length == 0, "*_Detect.dat 없음");

        foreach (var f in files)
        {
            var v = DetectDatReader.Read(f);
            Assert.Equal(new FileInfo(f).Length / 4, v.Length);
            Assert.All(v, x => Assert.False(float.IsNaN(x), f));
        }
    }
}
