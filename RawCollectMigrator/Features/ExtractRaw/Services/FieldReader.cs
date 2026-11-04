using System.IO;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>
/// 경계 검사 읽기를 이어서 하는 도우미. 한 번 실패하면 그 뒤로는 아무것도 읽지 않는다
/// (스트림 위치가 첫 실패 지점에 머문다 — "실패하면 즉시 중단" 과 같은 결과).
/// 호출자는 마지막에 <see cref="Ok"/> 만 확인한다.
/// </summary>
internal sealed class FieldReader
{
    private readonly BinaryReader _br;

    public FieldReader(BinaryReader br) => _br = br;

    /// <summary>지금까지의 읽기가 모두 성공했는지.</summary>
    public bool Ok { get; private set; } = true;

    public int Int32()
    {
        if (Ok && TryReadInt32(_br, out var v)) return v;
        Ok = false;
        return 0;
    }

    public uint UInt32()
    {
        if (Ok && TryReadUInt32(_br, out var v)) return v;
        Ok = false;
        return 0;
    }

    public long Int64()
    {
        if (Ok && TryReadInt64(_br, out var v)) return v;
        Ok = false;
        return 0;
    }

    public float Single()
    {
        if (Ok && TryReadSingle(_br, out var v)) return v;
        Ok = false;
        return 0;
    }

    public byte[] Bytes(int n)
    {
        if (Ok && TryReadBytesExact(_br, n, out var b)) return b;
        Ok = false;
        return Array.Empty<byte>();
    }

    public void Skip(int n)
    {
        if (!Ok || !TrySkip(_br, n)) Ok = false;
    }

    /// <summary>정렬 패딩 등 의미 없는 n바이트를 건너뛴다. 잔여가 모자라면 false(잘린 파일 방어).</summary>
    /// <param name="br">읽을 BinaryReader.</param>
    /// <param name="n">건너뛸 바이트 수.</param>
    /// <returns>정확히 n바이트를 건너뛰면 true.</returns>
    internal static bool TrySkip(BinaryReader br, int n)
    {
        if (br.BaseStream.Length - br.BaseStream.Position < n) return false;
        br.BaseStream.Position += n;
        return true;
    }

    /// <summary>지정 길이만큼 정확히 읽어낸다. 잔여 바이트가 부족해 요청 길이보다 적게 읽히면 false(잘린 파일 방어).</summary>
    /// <param name="br">읽을 BinaryReader.</param>
    /// <param name="len">읽어야 할 바이트 수.</param>
    /// <param name="bytes">읽은 바이트 배열(길이가 len과 다를 수 있음).</param>
    /// <returns>정확히 len바이트를 읽으면 true.</returns>
    private static bool TryReadBytesExact(BinaryReader br, int len, out byte[] bytes)
    { bytes = br.ReadBytes(len); return bytes.Length == len; }

    /// <summary>4바이트 Int32를 경계 검사 후 읽는다. 잔여 바이트가 4 미만이면 읽지 않고 false.</summary>
    /// <param name="br">읽을 BinaryReader.</param>
    /// <param name="v">읽은 값(실패 시 0).</param>
    /// <returns>읽기 성공 시 true.</returns>
    private static bool TryReadInt32(BinaryReader br, out int v)
    { v = 0; if (br.BaseStream.Length - br.BaseStream.Position < 4) return false; v = br.ReadInt32(); return true; }

    /// <summary>4바이트 UInt32를 경계 검사 후 읽는다. 잔여 바이트가 4 미만이면 읽지 않고 false.</summary>
    /// <param name="br">읽을 BinaryReader.</param>
    /// <param name="v">읽은 값(실패 시 0).</param>
    /// <returns>읽기 성공 시 true.</returns>
    private static bool TryReadUInt32(BinaryReader br, out uint v)
    { v = 0; if (br.BaseStream.Length - br.BaseStream.Position < 4) return false; v = br.ReadUInt32(); return true; }

    /// <summary>8바이트 Int64를 경계 검사 후 읽는다. 잔여 바이트가 8 미만이면 읽지 않고 false.</summary>
    /// <param name="br">읽을 BinaryReader.</param>
    /// <param name="v">읽은 값(실패 시 0).</param>
    /// <returns>읽기 성공 시 true.</returns>
    private static bool TryReadInt64(BinaryReader br, out long v)
    { v = 0; if (br.BaseStream.Length - br.BaseStream.Position < 8) return false; v = br.ReadInt64(); return true; }

    /// <summary>4바이트 IEEE754 Single을 경계 검사 후 읽는다. 잔여 바이트가 4 미만이면 읽지 않고 false.</summary>
    /// <param name="br">읽을 BinaryReader.</param>
    /// <param name="v">읽은 값(실패 시 0).</param>
    /// <returns>읽기 성공 시 true.</returns>
    private static bool TryReadSingle(BinaryReader br, out float v)
    { v = 0; if (br.BaseStream.Length - br.BaseStream.Position < 4) return false; v = br.ReadSingle(); return true; }
}
