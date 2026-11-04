using System.Diagnostics;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// 단주기 정밀분석 확정 결과 파일 판독: 정밀분석/TR/tr_식별결과.tmp · 정밀분석/AI/ai_식별결과.tmp.
/// C++ 가 구조체를 그대로 Write 한 이진 파일이다(MSVC 기본 정렬, long = 4바이트, BOOL = 4바이트, CP949).
/// 형식 근거: NAIMS1 APU 소스 TRScoring.h · AIScoring.h(구조체), FileReadWriteFunc.cpp Write…ResultListFile(쓰는 순서).
/// 파일이 없거나 머리가 깨졌으면 빈 목록, 중간에 끊기면 그때까지 읽은 이벤트를 돌려준다.
/// </summary>
public static class TmpFileReader
{
    /// <summary>sizeof(TR_SEGMENT_RESULT).</summary>
    private const int TrSegmentSize = 636;

    /// <summary>TR 세그먼트 하나에 든 TR_RESULT_ITEM 칸 수.</summary>
    private const int TrResultItemSlots = 8;

    /// <summary>이벤트 수가 이보다 크면 깨진 파일로 본다.</summary>
    private const int MaxEventCount = 1_000_000;

    /// <summary>TR 확정 결과(tr_식별결과.tmp)를 읽는다. 확정된 세그먼트만 기록돼 있다.</summary>
    public static List<TrTmpEventResult> ReadTr(string filePath)
    {
        var result = new List<TrTmpEventResult>();
        if (!File.Exists(filePath))
        {
            Debug.WriteLine("[ERR ] TR tmp not found: " + filePath);
            return result;
        }

        var enc = FixedWidthText.Cp949;
        using var fs = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs, enc, leaveOpen: false);
        if (fs.Length < 4) return result;

        int eventCount = br.ReadInt32();
        if (eventCount < 0 || eventCount > MaxEventCount)
        {
            Debug.WriteLine("[ERR ] TR tmp: invalid eventCount=" + eventCount);
            return result;
        }

        for (int i = 0; i < eventCount; i++)
        {
            if (fs.Length - fs.Position < 12) break;
            var ev = new TrTmpEventResult
            {
                EventId = br.ReadInt32(),          // long m_lEventID
                ConfirmedCount = br.ReadInt32(),   // long m_lConfirmedCount
                SegmentCount = br.ReadInt32(),     // long m_lSegmentCount
            };

            // C++ 는 m_iConfirmedItem != 0 인(확정된) 세그먼트만 썼다.
            if (fs.Length - fs.Position < (long)ev.ConfirmedCount * TrSegmentSize)
            {
                Debug.WriteLine("[ERR ] TR tmp: event[" + i + "] not enough bytes for " + ev.ConfirmedCount + " segments");
                break;
            }
            for (int j = 0; j < ev.ConfirmedCount; j++)
                ev.Segments.Add(ReadTrSegment(br, enc));
            result.Add(ev);
        }
        return result;
    }

    /// <summary>TR_SEGMENT_RESULT(636바이트) 하나.</summary>
    private static TrTmpSegmentResult ReadTrSegment(BinaryReader br, Encoding enc)
    {
        int segmentId = br.ReadInt32();                 // 0   long tr_segment_id
        _ = br.ReadInt32();                             // 4   int m_iTRResultItemCount (쓰지 않는다)
        int confirmedItem = br.ReadInt32();             // 8   int m_iConfirmedItem
        string sourceName = ReadFixed(br, enc, 31);     // 12  char m_strSourceName[31]
        byte type = br.ReadByte();                      // 43  byte m_byteType
        string comment = ReadFixed(br, enc, 81);        // 44  char m_strComment[81]
        br.ReadBytes(3);                                // 125 정렬 채움
        float matchRate = br.ReadSingle();              // 128 float match_rate
        string audioSnippet = ReadFixed(br, enc, 81);   // 132 char m_strAudioSnippetFileName[81]
        br.ReadBytes(3);                                // 213 정렬 채움
        bool isMergedCls = br.ReadInt32() != 0;         // 216 BOOL m_bIsMergedCls
        var items = new TrResultItem[TrResultItemSlots]; // 220 TR_RESULT_ITEM[8] (8 × 52)
        for (int k = 0; k < items.Length; k++)
            items[k] = ReadTrResultItem(br, enc);

        return new TrTmpSegmentResult
        {
            SegmentId = segmentId,
            ConfirmedItem = confirmedItem,
            SourceName = sourceName,
            Type = type,
            Comment = comment,
            MatchRate = matchRate,
            AudioSnippetFileName = audioSnippet,
            IsMergedCls = isMergedCls,
            // 1~8 → 그 후보, -1 = UNKNOWN, -2 = 운용자 확정 → 후보 없음
            ConfirmedResultItem = confirmedItem is >= 1 and <= TrResultItemSlots ? items[confirmedItem - 1] : null,
        };
    }

    /// <summary>TR_RESULT_ITEM(52바이트) 하나.</summary>
    private static TrResultItem ReadTrResultItem(BinaryReader br, Encoding enc)
    {
        var item = new TrResultItem
        {
            DbTrSegId = br.ReadInt32(),            // 0  long db_tr_seg_id
            SourceName = ReadFixed(br, enc, 30),   // 4  char tr_source_name[30]
            Type = br.ReadByte(),                  // 34 byte tr_type
        };
        br.ReadByte();                             // 35 정렬 채움
        item.Score = br.ReadSingle();              // 36 float score
        item.MatchRate = br.ReadSingle();          // 40 float match_rate
        item.Rank = br.ReadInt32();                // 44 int rank
        item.IsConfirmed = br.ReadInt32() != 0;    // 48 BOOL b_IsConfirmed
        return item;
    }

    /// <summary>
    /// AI 확정 결과(ai_식별결과.tmp)를 읽는다.
    /// 후보 영역이 중간에 끊기면 그 이벤트는 버리고 멈추고, 세그먼트가 끊기면 그 후보까지는 남긴다(레거시 판독기와 같다).
    /// </summary>
    public static List<AiTmpEventResult> ReadAi(string filePath)
    {
        var result = new List<AiTmpEventResult>();
        if (!File.Exists(filePath))
        {
            Debug.WriteLine("[ERR ] AI 파일이 없습니다: " + filePath);
            return result;
        }

        using var br = new BinaryReader(File.Open(filePath, FileMode.Open, FileAccess.Read));
        var cur = new TmpCursor(br, FixedWidthText.Cp949);
        if (!cur.TryInt(out int eventCount))
        {
            Debug.WriteLine("[ERR ] AI 이벤트 개수 읽기 실패");
            return result;
        }

        for (int i = 0; i < eventCount; i++)
        {
            try
            {
                result.Add(ReadAiEvent(cur));
            }
            catch (EndOfStreamException ex)
            {
                Debug.WriteLine("[WARN] AI[" + i + "] " + ex.Message + " — 중단");
                break;
            }
        }
        return result;
    }

    /// <summary>AI_EVENT_RESULT 하나와(확정 방식이 1 · 2 이면) 후보 하나.</summary>
    private static AiTmpEventResult ReadAiEvent(TmpCursor cur)
    {
        var ev = new AiTmpEventResult
        {
            EventId = cur.Int("EventID"),
            ConfirmedSonarName = cur.Text(31),     // char m_ConfirmedSonarName[31]
            ConfirmedPulseName = cur.Text(31),     // char m_ConfirmedPulseName[31]
            ConfirmedComment = cur.Text(81),       // char m_ConfirmedComment[81]
            ConfirmedScore = cur.Float("ConfirmedScore"),
            ConfirmMode = cur.Int("ConfirmMode"),
            ConfirmedDbPulseId = cur.Int("ConfirmedDBPulseID"),
        };
        if (ev.ConfirmMode is 1 or 2) ev.Candidates.Add(ReadAiCandidate(cur));
        return ev;
    }

    private static AiTmpCandidate ReadAiCandidate(TmpCursor cur)
    {
        var cand = new AiTmpCandidate
        {
            DbPulseId = cur.Int("Candidate DBPulseID"),
            PulseName = cur.Text(31),              // char m_PulseName[31]
            SonarName = cur.Text(31),              // char m_SonarName[31]
            Score = cur.Double("Candidate Score"),
            Rank = cur.Int("Candidate Rank"),
            SegmentCount = cur.Int("Candidate SegmentCount"),
            IsSelected = cur.Int("Candidate IsSelected") != 0,
        };

        // 따로 기록된 세그먼트 수(int iSegCnt). 없으면 0.
        if (!cur.TryInt(out int segCount)) segCount = 0;
        for (int j = 0; j < segCount; j++)
        {
            if (ReadAiSegment(cur) is not { } seg)
            {
                Debug.WriteLine("[WARN] AI Seg[" + j + "] 누락 — 이 후보의 세그먼트 읽기 중단");
                break;
            }
            cand.Segments.Add(seg);
        }
        return cand;
    }

    /// <summary>AI_SEGMENT_RESULT(long · long · int · [정렬 4] · double = 24바이트). 끊겼으면 null.</summary>
    private static AiTmpSegmentResult? ReadAiSegment(TmpCursor cur)
    {
        if (!cur.TryInt(out int dbSegmentId) || !cur.TryInt(out int segmentId) || !cur.TryInt(out int rank))
            return null;
        cur.Skip(4);   // double 을 8바이트 경계에 맞추는 채움
        if (!cur.TryDouble(out double score)) return null;
        return new AiTmpSegmentResult { DbSegmentId = dbSegmentId, SegmentId = segmentId, Rank = rank, Score = score };
    }

    private static string ReadFixed(BinaryReader br, Encoding enc, int bytes) =>
        enc.GetString(br.ReadBytes(bytes)).TrimEnd('\0', ' ');
}
