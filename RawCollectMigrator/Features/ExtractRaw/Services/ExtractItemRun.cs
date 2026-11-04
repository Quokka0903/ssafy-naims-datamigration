using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.ExtractRaw.Models;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>항목 한 건을 이관하는 동안의 공유 상태(연결 · 트랜잭션 · 진행 보고 · 집계).</summary>
internal sealed class ExtractItemRun
{
    public ExtractItemRun(SqlConnection conn, SqlTransaction tx, ExtractItem item, TargetProfile profile,
                   ExtractOptions options, ExtractProgress prog, IProgress<ExtractProgress>? progress,
                   CancellationToken ct)
    {
        Conn = conn;
        Tx = tx;
        Item = item;
        Profile = profile;
        Options = options;
        _prog = prog;
        _progress = progress;
        Ct = ct;
    }

    private readonly ExtractProgress _prog;
    private readonly IProgress<ExtractProgress>? _progress;

    public SqlConnection Conn { get; }
    public SqlTransaction Tx { get; }
    public ExtractItem Item { get; }
    public TargetProfile Profile { get; }
    public ExtractOptions Options { get; }
    public CancellationToken Ct { get; }

    public int SigId { get; set; }
    public DateTime RecordingTime { get; set; }
    /// <summary>넣은 EXTRACT_DATA_STORE 행 수.</summary>
    public int DataCount { get; set; }
    /// <summary>넣은 상세(NB_SIG · SS_EVENT) 행 수.</summary>
    public int DetailCount { get; set; }
    /// <summary>크기 초과 · 짝 없음 · 시작시각 중복으로 넣지 않은 WAV 수.</summary>
    public int Skipped { get; set; }

    /// <summary>진행 단계를 바꾸고 보고한다.</summary>
    public void Phase(string phase)
    {
        _prog.Phase = phase;
        _progress?.Report(_prog);
    }
}
