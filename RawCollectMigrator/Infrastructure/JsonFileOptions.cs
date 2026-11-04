using System.Text.Encodings.Web;
using System.Text.Json;

namespace RawCollectMigrator.Infrastructure;

/// <summary>
/// 설정 · 결정 파일(JSON)을 읽고 쓸 때 쓰는 직렬화 옵션. 옵션 객체는 만들 때 비용이 커서 한 번 만들어 재사용한다(CA1869).
/// </summary>
public static class JsonFileOptions
{
    /// <summary>들여쓰기만(사람이 열어 보는 결정 파일).</summary>
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>들여쓰기 + 한글을 \uXXXX 로 바꾸지 않음(사람이 열어 보는 설정 파일).</summary>
    public static readonly JsonSerializerOptions IndentedReadable = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>사람이 손으로 고치는 규칙 파일 읽기: 대소문자 무시 · 주석 · 끝 쉼표 허용.</summary>
    public static readonly JsonSerializerOptions Lenient = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}
