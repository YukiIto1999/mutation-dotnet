using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>一つのテスト assembly を常駐で繰り返し実行するホスト</summary>
/// <remarks>
/// 一意識別子は発見から実行・結果まで同じで検出テストの同定にも使う文字列
/// 識別子が重複した場合は発見で失敗
/// 要求の空・重複・未知と要求したテストの結果の欠落・skip・テスト結果の外の異常は生存や成功に見せず理由付きの失敗
/// </remarks>
public interface ITestHost : IDisposable
{
    /// <summary>全テストの一意識別子の発見順の列挙</summary>
    /// <returns>発見したテストの重複のない一意識別子</returns>
    IReadOnlyList<string> Discover();

    /// <summary>trait の除外の条件に一致して発見の名簿から除いたテストの件数</summary>
    int Excluded { get; }

    /// <summary>テストの無変異対照の実行</summary>
    /// <param name="request">対象テストの順序と被覆の帰属方法の指定</param>
    /// <returns>
    /// 要求順の全テストの結果
    /// 帰属させない被覆は実行全体の観測
    /// 不正な要求や観測では失敗
    /// </returns>
    WorkerResponse Baseline(WorkerRequest.Baseline request);

    /// <summary>一変異を活性化した選択テストの実行</summary>
    /// <param name="request">変異と対象テストと打ち切り方の指示</param>
    /// <returns>
    /// 検査の結末
    /// テストを特定できないときと失敗がなく全テストの成功も観測できないときは失敗
    /// </returns>
    WorkerResponse Run(WorkerRequest.Run request);

    /// <summary>全テストを証明付き共有実行の単位ごとに一回ずつ直列に走らせる無変異対照の実行</summary>
    /// <param name="request">
    /// 対象テスト
    /// 単位を並べるのに使う所要時間
    /// </param>
    /// <returns>
    /// 全テストの結果と単位を走らせた順
    /// どれかの単位で全テストの成功を観測できなければ失敗
    /// </returns>
    WorkerResponse SerialControl(WorkerRequest.SerialControl request);

    /// <summary>一つの単位のテストを今の process の状態から実行して前後の状態を照合する処理</summary>
    /// <param name="request">単位のテストと変異と照合の指定</param>
    /// <returns>実行と照合の結果(走らせられないときは失敗)</returns>
    WorkerResponse Step(WorkerRequest.Step request);
}
