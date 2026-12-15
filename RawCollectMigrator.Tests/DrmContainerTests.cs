using System.IO;
using System.Text;
using RawCollectMigrator.Features.ExtractRaw.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// Fasoo DRM 로 감싼 인덱스 파일(실측: FTASTCIS SPSlist.txt)이 파서 결함처럼 보이는
/// 「이벤트 헤더 인식 실패」 가 아니라 원인 그대로 보고되는지. 판독 순서·실패 처리는 건드리지 않는다.
/// </summary>
public sealed class DrmContainerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "drm_" + Guid.NewGuid().ToString("N"));
    public DrmContainerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* 임시 폴더 */ } }

    private string FasooFile(string name)
    {
        var path = Path.Combine(_dir, name);
        var head = Encoding.ASCII.GetBytes("<!-- FasooSecureContainer - Ver FSN 1.1 -->");
        var body = new byte[7984 - head.Length];
        new Random(7).NextBytes(body);
        File.WriteAllBytes(path, head.Concat(body).ToArray());
        return path;
    }

    [Fact]
    public void SpsList_fasoo_file_reports_the_cause_not_a_header_error()
    {
        var (events, layout, error) = SpsListReader.Read(FasooFile("SPSlist.txt"));
        Assert.Empty(events);
        Assert.Null(layout);
        Assert.Equal(DrmContainer.Message, error);
    }

    [Fact]
    public void EventList_fasoo_file_reports_the_cause()
    {
        var (_, events, error) = EventListReader.Read(FasooFile("이벤트리스트.lst"));
        Assert.Empty(events);
        Assert.Equal(DrmContainer.Message, error);
    }

    [Fact]
    public void Plain_event_list_is_not_mistaken_for_fasoo()
    {
        var path = Path.Combine(_dir, "plain.lst");
        File.WriteAllText(path, "0\r\n", Encoding.GetEncoding(949));
        Assert.False(DrmContainer.IsFasoo(path));
        var (_, events, error) = EventListReader.Read(path);
        Assert.Empty(events);
        Assert.NotEqual(DrmContainer.Message, error);
    }

    [Fact]
    public void Missing_file_is_not_fasoo_and_keeps_the_old_success_result()
    {
        var path = Path.Combine(_dir, "nope.lst");
        Assert.False(DrmContainer.IsFasoo(path));
        Assert.Null(EventListReader.Read(path).error);
        Assert.Null(SpsListReader.Read(path).error);
    }
}
