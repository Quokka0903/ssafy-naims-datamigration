using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:bext보정] [NAIMS-ISSUE:WAV-BEXT] (사용자 승인 2026-12-14, NEEDS_DECISION D8)
/// <summary>
/// 스니펫 원음(wav) 의 <b>헤더만</b> NAIMS2 계약대로 고친다. 샘플 데이터는 건드리지 않는다.
///
/// <para><b>계약(NAIMS2 클라이언트)</b> — <c>AIATUSW/Common/Time/TimestampWavCodec.cs</c>, <c>Worker/WavFileWorker.cs</c>:
/// 클라이언트는 wav 시각을 bext 로만 읽는다. <c>OriginationDate</c>="yyyy-MM-dd"(UTC) @320(10B),
/// <c>OriginationTime</c>="HH:mm:ss"(UTC, 콜론) @330(8B), <c>TimeReference</c>(UTC 자정 기준 샘플 번호) Low@338·High@342
/// (선언 크기가 정확히 860 이고 @346 이 0 또는 &gt;3 이면 예약 2B 가 낀 배치라 각각 +2). 읽을 때 +9h 하여 KST 로 쓴다.
/// 주석: 「DB 의 모든 WAV 는 이관 프로그램이 bext(UTC 기록)+TimeReference 를 채운다」 — 이관기의 몫이다.</para>
///
/// <para><b>레거시 실측</b>(D:\NAIMS1_Ref wav 51개): bext 시각이 「파일 만든 시각」이고 구분자가 하이픈(<c>11-21-02</c>)이라
/// 클라이언트가 파싱하지 못하고, TimeReference 는 전부 0 이다. 그대로 두면 AI 스니펫 시간축이 「현재 시각」으로 그려진다.</para>
///
/// <para><b>하는 일</b> ① bext 의 날짜·시각·TimeReference 를 호출자가 준 KST 시작 시각에서 만든 값으로 다시 쓴다
/// (bext 가 없으면 표준 858B 로 새로 만든다). ② RIFF 크기·data 크기가 실제 파일 길이와 어긋나면 맞춘다
/// (클라이언트 <c>BwfFile.Read(byte[])</c> 는 RIFF 크기+8 == 길이를 엄격 검사한다).
/// 시각을 모르면(<c>kstStart</c> == null) ①은 하지 않는다 — 날짜를 지어내지 않는다.</para>
///
/// <para>순수 함수다 — 같은 입력이면 같은 바이트. 재실행·대조가 결정적이다.</para>
/// </summary>
public static class WavBextRewriter
{
    public enum BextAction { Unchanged, Rewritten, Inserted }

    /// <param name="Data">결과 바이트. 바뀐 것이 없으면 입력 배열 그대로.</param>
    /// <param name="Bext">bext 처리 결과.</param>
    /// <param name="SizesFixed">RIFF/data 크기 필드를 실제 길이에 맞췄는가.</param>
    /// <param name="Note">고치지 못한 사유(형식 이상 등). 정상이면 null.</param>
    public sealed record Result(byte[] Data, BextAction Bext, bool SizesFixed, string? Note);

    /// <summary>bext 표준 본문 크기(EBU Tech 3285 v1, CodingHistory 없음) — 레거시 파일과 같다.</summary>
    internal const int StandardBextBody = 858;
    /// <summary>클라이언트 쓰기 규격(Time 뒤 예약 2B).</summary>
    internal const int ReservedBextBody = 860;
    /// <summary>클라이언트 파서가 읽어 주는 최소 bext 본문 크기.</summary>
    internal const int MinParsableBext = 602;
    private const int UtcToKstHours = 9;

    private readonly record struct Chunk(string Id, int HeaderOff, int BodyOff, int Len);

    public static Result Fix(byte[] wav, DateTime? kstStart, int startMicros = 0)
    {
        if (wav == null || wav.Length < 12
            || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF"
            || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
            return new Result(wav ?? Array.Empty<byte>(), BextAction.Unchanged, false, "RIFF/WAVE 아님");

        var chunks = Scan(wav, out Chunk data, out string? bad);
        if (bad != null) return new Result(wav, BextAction.Unchanged, false, bad);

        // ── ① bext ──
        byte[] work = wav;
        BextAction action = BextAction.Unchanged;
        if (kstStart is { } kst && kst.Year >= 1971)
            work = ReplaceBext(wav, chunks, kst, startMicros, out action);

        // ── ② 크기 필드 ── (bext 가 data 앞에 있으므로 data 위치는 길이 변화만큼 밀린다)
        int dataOff = data.HeaderOff + (work.Length - wav.Length);
        byte[] sized = FixSizes(work, dataOff);
        bool sizesFixed = !ReferenceEquals(sized, work);

        if (action == BextAction.Unchanged && !sizesFixed) return new Result(wav, BextAction.Unchanged, false, null);
        return new Result(sized, action, sizesFixed, null);
    }

    /// <summary>청크 훑기: data 를 만나면 거기서 멈춘다(data 선언 크기는 틀릴 수 있어 믿지 않는다).</summary>
    private static List<Chunk> Scan(byte[] wav, out Chunk data, out string? bad)
    {
        var chunks = new List<Chunk>();
        data = default;
        bad = "data 청크 없음";
        int off = 12;
        while (off + 8 <= wav.Length)
        {
            string id = Encoding.ASCII.GetString(wav, off, 4);
            long len = BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(off + 4, 4));
            var c = new Chunk(id, off, off + 8, (int)Math.Min(len, int.MaxValue));
            chunks.Add(c);
            if (id == "data") { data = c; bad = null; break; }
            if (off + 8L + len > wav.Length) { bad = $"청크 {id} 크기가 파일을 넘음"; break; }
            off = (int)(off + 8 + len + (len & 1));
        }
        return chunks;
    }

    /// <summary>bext 청크를 시각이 든 새 것으로 바꾼다(없으면 RIFF 헤더 바로 뒤에 끼운다).</summary>
    private static byte[] ReplaceBext(byte[] wav, List<Chunk> chunks, DateTime kst, int micros, out BextAction action)
    {
        uint fs = 0;
        foreach (var c in chunks)
            if (c.Id == "fmt " && c.Len >= 8)
                fs = BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(c.BodyOff + 4, 4));

        var bext = chunks.FirstOrDefault(c => c.Id == "bext");
        bool has = bext.Id == "bext";
        byte[] body = has ? wav.AsSpan(bext.BodyOff, bext.Len).ToArray() : new byte[StandardBextBody];
        if (body.Length < MinParsableBext)
        {   // 클라이언트가 못 읽는 짧은 bext — 표준 크기로 넓히고 앞부분은 보존
            var wide = new byte[StandardBextBody];
            Array.Copy(body, wide, body.Length);
            body = wide;
        }
        WriteBextTime(body, kst, micros, fs);

        action = has ? BextAction.Rewritten : BextAction.Inserted;
        return Splice(wav, has ? bext.HeaderOff : 12,
                      has ? 8 + bext.Len + (bext.Len & 1) : 0, BuildChunk("bext", body));
    }

    /// <summary>bext 본문의 날짜·시각·TimeReference 를 쓴다(KST 입력 → UTC 기록).</summary>
    internal static void WriteBextTime(byte[] body, DateTime kstWall, int micros, uint fs)
    {
        var utc = kstWall.AddHours(-UtcToKstHours);
        var inv = CultureInfo.InvariantCulture;
        WriteAscii(body, 320, 10, utc.ToString("yyyy-MM-dd", inv));
        WriteAscii(body, 330, 8, utc.ToString("HH:mm:ss", inv));

        long secOfDay = utc.Hour * 3600L + utc.Minute * 60L + utc.Second;
        long total = secOfDay * fs + (fs == 0 ? 0 : (long)micros * fs / 1_000_000L);

        int shift = IsReservedLayout(body) ? 2 : 0;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(338 + shift, 4), unchecked((uint)(total & 0xFFFFFFFFL)));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(342 + shift, 4), unchecked((uint)((total >> 32) & 0xFFFFFFFFL)));
    }

    /// <summary>클라이언트 <c>BwfFile.IsBextWithReserved</c> 와 같은 판정.</summary>
    internal static bool IsReservedLayout(byte[] body)
    {
        if (body.Length != ReservedBextBody) return false;
        ushort versionIfStandard = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(346, 2));
        return versionIfStandard == 0 || versionIfStandard > 3;
    }

    private static void WriteAscii(byte[] b, int at, int width, string s)
    {
        Array.Clear(b, at, width);
        Encoding.ASCII.GetBytes(s.AsSpan(0, Math.Min(s.Length, width)), b.AsSpan(at, width));
    }

    private static byte[] BuildChunk(string id, byte[] body)
    {
        var c = new byte[8 + body.Length + (body.Length & 1)];
        Encoding.ASCII.GetBytes(id, 0, 4, c, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(4, 4), (uint)body.Length);
        body.CopyTo(c, 8);
        return c;
    }

    /// <summary>[at, at+removeLen) 를 <paramref name="insert"/> 로 바꾼 새 배열.</summary>
    private static byte[] Splice(byte[] src, int at, int removeLen, byte[] insert)
    {
        var r = new byte[src.Length - removeLen + insert.Length];
        Array.Copy(src, 0, r, 0, at);
        insert.CopyTo(r, at);
        Array.Copy(src, at + removeLen, r, at + insert.Length, src.Length - at - removeLen);
        return r;
    }

    /// <summary>
    /// RIFF 크기를 길이−8 에 맞춘다. data 선언 크기가 실제와 다르면, <b>data 뒤에 정상 청크가 이어지지 않을 때만</b>
    /// data 크기도 실제 남은 길이로 맞춘다(수집 중 잘린 파일·헤더를 마무리하지 못한 파일).
    /// 입력 배열은 건드리지 않는다 — 고칠 것이 있으면 복사본을 돌려주고, 없으면 같은 배열을 돌려준다.
    /// <para>data 뒤에 정상 청크가 이어지는지는 「FourCC 가 인쇄 가능 ASCII 이고 그 크기가 남은 길이 안에 들어오는가」로 본다.
    /// 샘플 데이터가 우연히 이 모양일 확률은 무시할 만큼 낮다(실측한 어긋난 3개는 모두 뒤가 샘플이었다).</para>
    /// </summary>
    private static byte[] FixSizes(byte[] w, int dataOff)
    {
        long remain = w.Length - (dataOff + 8L);
        long declared = BinaryPrimitives.ReadUInt32LittleEndian(w.AsSpan(dataOff + 4, 4));
        uint riff = BinaryPrimitives.ReadUInt32LittleEndian(w.AsSpan(4, 4));

        bool fixData = declared != remain
            && !(declared < remain && LooksLikeChunk(w, dataOff + 8 + declared + (declared & 1)));
        bool fixRiff = riff != (uint)(w.Length - 8);
        if (!fixData && !fixRiff) return w;

        var r = (byte[])w.Clone();
        if (fixData) BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(dataOff + 4, 4), (uint)remain);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(4, 4), (uint)(r.Length - 8));
        return r;
    }

    private static bool LooksLikeChunk(byte[] w, long at)
    {
        if (at + 8 > w.Length) return false;
        for (int i = 0; i < 4; i++)
        {
            byte c = w[at + i];
            if (c < 0x20 || c > 0x7E) return false;
        }
        long len = BinaryPrimitives.ReadUInt32LittleEndian(w.AsSpan((int)at + 4, 4));
        return at + 8 + len <= w.Length;
    }
}
