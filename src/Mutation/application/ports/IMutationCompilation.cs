using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>対象の再構築と schemata コンパイルを担う port</summary>
public interface IMutationCompilation
{
    /// <summary>csc 呼び出しから変異 assembly 一式への写像</summary>
    /// <param name="sut">対象 project の csc 呼び出し</param>
    /// <param name="mutatedDirectory">変異 assembly を書き出す directory</param>
    /// <param name="policy">どこを変異させるかの選別方針</param>
    /// <param name="aggregateCoverageOnly">全件走査の到達集合だけを必要とする対象の指定</param>
    /// <param name="cancellation">コンパイル診断を中断する要求</param>
    /// <returns>成功なら成果一式(失敗なら診断付きの失敗)</returns>
    Task<Result<MutatedArtifact, PipelineFailure>> CompileAsync(
        CscInvocation sut,
        string mutatedDirectory,
        MutationPolicy policy,
        bool aggregateCoverageOnly,
        CancellationToken cancellation
    );
}
