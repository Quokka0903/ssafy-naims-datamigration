using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// .tmp 이진 파일을 칸 단위로 읽는 커서. 숫자 칸은 남은 바이트가 모자라면 실패(Try…: false, 그 밖: EndOfStreamException),
/// 문자열 칸은 남은 만큼만 읽는다(레거시 판독기와 같다 — ReadBytes 는 모자라도 예외를 내지 않았다).
/// </summary>
internal sealed class TmpCursor
{
    private readonly BinaryReader _br;
    private readonly Encoding _enc;

    public TmpCursor(BinaryReader br, Encoding enc)
    {
        _br = br;
        _enc = enc;
    }

    private long Remaining => _br.BaseStream.Length - _br.BaseStream.Position;

    public bool TryInt(out int value)
    {
        if (Remaining < 4) { value = 0; return false; }
        value = _br.ReadInt32();
        return true;
    }

    public bool TryDouble(out double value)
    {
        if (Remaining < 8) { value = 0; return false; }
        value = _br.ReadDouble();
        return true;
    }

    /// <summary>4바이트 정수. 모자라면 무엇이 빠졌는지 담은 EndOfStreamException.</summary>
    public int Int(string field) => TryInt(out int v) ? v : throw new EndOfStreamException(field + " 누락");

    public float Float(string field)
    {
        if (Remaining < 4) throw new EndOfStreamException(field + " 누락");
        return _br.ReadSingle();
    }

    public double Double(string field) => TryDouble(out double v) ? v : throw new EndOfStreamException(field + " 누락");

    /// <summary>고정폭 문자열(NUL · 공백 뒤 자름).</summary>
    public string Text(int bytes) => _enc.GetString(_br.ReadBytes(bytes)).TrimEnd('\0', ' ');

    public void Skip(int bytes) => _br.ReadBytes(bytes);
}
