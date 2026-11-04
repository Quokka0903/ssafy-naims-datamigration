using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Features.Supplement.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>발췌 항목을 펼칠 때 보여 줄 상세(보조정보 · SPSlist · 이벤트리스트 판독 결과)를 읽어 항목에 채운다.</summary>
public static class ExtractDetailLoader
{
    public static async Task LoadAsync(ExtractItem it)
    {
        it.DetailLoading = true;
        try
        {
            // 1) alg 전체 스키마 파싱 (Main 프로젝트 AlgReader 이식본)
            if (it.HasAlg && !string.IsNullOrEmpty(it.AlgPath))
            {
                await Task.Run(() =>
                {
                    it.ParsedAlg   = AlgParser.TryParse(it.AlgPath!);                        // 헤더 요약
                    it.Supplement  = SupplementView.TryLoad(it.AlgPath!); // 전체 구조
                });
            }

            // 2) 단주기: SPS/LST 파싱 결과
            if (it.Kind == ExtractKind.ShortPeriod) await LoadShortPeriodAsync(it);
        }
        finally
        {
            it.DetailLoading = false;
        }
    }

    private static async Task LoadShortPeriodAsync(ExtractItem it)
    {
        (LstHeader hdr, List<SdEvent> lstEvts, List<SdEvent> spsEvts,
         string? spsLayout, string? error) result = default;
        await Task.Run(() =>
        {
            var lst = it.HasEventList && !string.IsNullOrEmpty(it.EventListPath)
                ? EventListReader.Read(it.EventListPath!)
                : (header: new LstHeader(), events: new List<SdEvent>(), error: (string?)null);
            var sps = it.HasSpsList && !string.IsNullOrEmpty(it.SpsListPath)
                ? SpsListReader.Read(it.SpsListPath!)
                : (events: new List<SdEvent>(), layout: (string?)null, error: (string?)null);
            // 파싱 실패 사유는 합쳐서 화면에 드러낸다(침묵 부분-결과 금지).
            var err = string.Join(" / ", new[] { lst.error, sps.error }.Where(s => !string.IsNullOrEmpty(s)));
            result = (lst.header, lst.events, sps.events, sps.layout, err.Length == 0 ? null : err);
        });

        it.LstHeader = result.hdr;

        it.LstEvents.Clear();
        foreach (var ev in result.lstEvts) it.LstEvents.Add(ev);
        int lstSegTotal = result.lstEvts.Sum(e => e.SegmentCount);
        it.LstSummary = $"(이벤트 {result.lstEvts.Count} / 세그먼트 합 {lstSegTotal})";

        it.SpsEvents.Clear();
        foreach (var ev in result.spsEvts) it.SpsEvents.Add(ev);
        int spsSegTotal = result.spsEvts.Sum(e => e.SegmentCount);
        int aiTotal = result.spsEvts.Sum(e => e.AiSegmentCount);
        int trTotal = result.spsEvts.Sum(e => e.TrSegmentCount);
        it.SpsSummary = $"(이벤트 {result.spsEvts.Count} / 세그먼트 {spsSegTotal} = AI {aiTotal}/TR {trTotal})";
        // 어느 레거시 포맷으로 읽혔는지 드러낸다 — AAS(packed) 인지 CDMU(구조체 통째) 인지가
        // 값 해석·재현에 필요하고, 이관 로그의 원천 표기와 대조할 수 있어야 한다.
        if (result.spsLayout != null)
            it.SpsSummary += $"   [{SpsListReader.DescribeLayout(result.spsLayout)}]";

        // 파싱이 도중에 끊겼으면 요약에 명시 — 부분 결과가 정상으로 보이지 않게 한다.
        if (result.error != null)
            it.LstSummary += $"   ⚠ {result.error}";
    }
}
