using System.IO;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.Supplement.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.Collection.Services;

/// <summary>수집 임무폴더 행을 펼칠 때 보여 줄 상세(보조정보.alg 판독 · WAV 헤더)를 읽어 행에 채운다. DB 는 건드리지 않는다.</summary>
public static class CollectionDetailLoader
{
    /// <summary>
    /// (1) 보조정보.alg를 파싱해 헤더 요약과 전체 스키마를 채우고,
    /// (2) 각 WAV 헤더(샘플레이트·채널·비트·길이)를 SMB 대역폭을 고려해 순차 파싱한다(병렬 회피).
    /// 진행 중에는 <see cref="CollectionRow.DetailLoading"/>를 세운다.
    /// </summary>
    public static async Task LoadAsync(CollectionRow row)
    {
        row.DetailLoading = true;
        try
        {
            // 1) 보조정보.alg 파싱 — 헤더 요약 + 전체 스키마(발췌 원음 탭과 공용)
            if (row.HasSupplementAlg && !string.IsNullOrEmpty(row.SupplementAlgPath))
            {
                await Task.Run(() =>
                {
                    row.ParsedAlg  = AlgParser.TryParse(row.SupplementAlgPath!);
                    row.Supplement = SupplementView.TryLoad(row.SupplementAlgPath!);
                });
            }

            // 2) WAV 헤더 순차 파싱 (SMB 대역폭 고려해 병렬 회피)
            var items = await Task.Run(() => ReadWavHeaders(row.WavFiles));

            row.WavDetails.Clear();
            foreach (var it in items) row.WavDetails.Add(it);
        }
        finally
        {
            row.DetailLoading = false;
        }
    }

    private static List<WavDetailRow> ReadWavHeaders(string[] wavFiles)
    {
        var list = new List<WavDetailRow>(wavFiles.Length);
        foreach (var wav in wavFiles)
        {
            long size = 0;
            try { size = new FileInfo(wav).Length; } catch { /* 크기를 못 읽어도 헤더는 시도한다 */ }
            var h = WavHeader.TryRead(wav);
            list.Add(new WavDetailRow
            {
                FileName = Path.GetFileName(wav),
                FullPath = wav,
                SizeBytes = size,
                SampleRate = h.SampleRate,
                Channels = h.Channels,
                BitsPerSample = h.BitsPerSample,
                AudioLengthSec = h.AudioLengthSec,
            });
        }
        return list;
    }
}
