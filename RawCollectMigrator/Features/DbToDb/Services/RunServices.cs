using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// DB→DB 이관 실행 한 번 동안 유효한 공유 상태와 협력 객체 묶음.
/// 타겟 연결 · 트랜잭션이 열린 뒤 <see cref="DbToDbExecutor"/> 가 만들고, 실행이 끝나면 버린다.
/// </summary>
internal sealed class RunServices
{
    /// <summary>공유 상태를 받아 협력 객체를 모두 만든다(이 실행의 조립 지점).</summary>
    internal RunServices(
        DbToDbOptions options, Action<string> log, CryptoContext crypto, IdRemapper ids, TargetSchema target,
        TargetProfile profile, SnippetContentProvider? snippets, Dictionary<string, HashSet<long>>? classScope,
        SqlConnection connection, SqlTransaction? transaction)
    {
        Options = options;
        Log = log;
        Crypto = crypto;
        Ids = ids;
        Target = target;
        Snippets = snippets;
        ClassScope = classScope;
        Connection = connection;
        Transaction = transaction;

        Values = new InsertValueBuilder(options, log, crypto, ids, profile, snippets);
        Store = new TargetRowStore(options, log, crypto, ids, connection, transaction, classScope);
        Conflicts = new ConflictHandler(options, log, connection, transaction, Values, Store);
        Source = new SourceTableReader(options, log, crypto, ids, connection, transaction);
    }

    public DbToDbOptions Options { get; }
    public Action<string> Log { get; }
    public CryptoContext Crypto { get; }
    public IdRemapper Ids { get; }
    /// <summary>타겟 스키마(계획 테이블 + 산출 자식표).</summary>
    public TargetSchema Target { get; }
    public SnippetContentProvider? Snippets { get; }
    /// <summary>CLASS 범위 필터(테이블 → 허용 소스 PK). null 이면 전체.</summary>
    public Dictionary<string, HashSet<long>>? ClassScope { get; }
    /// <summary>공유 타겟 연결.</summary>
    public SqlConnection Connection { get; }
    /// <summary>Trial · Commit 트랜잭션. DryRun 이면 null.</summary>
    public SqlTransaction? Transaction { get; }

    /// <summary>행 값 산출기.</summary>
    public InsertValueBuilder Values { get; }
    /// <summary>타겟 조회 · 쓰기.</summary>
    public TargetRowStore Store { get; }
    /// <summary>멱등 충돌 처리.</summary>
    public ConflictHandler Conflicts { get; }
    /// <summary>소스 테이블 읽기.</summary>
    public SourceTableReader Source { get; }

    /// <summary>테이블이 바뀔 때 경고 카운터를 누적할 결과 객체를 갈아 끼운다.</summary>
    public void SetCurrentResult(TableResult res)
    {
        Values.CurrentResult = res;
        Store.CurrentResult = res;
    }
}
