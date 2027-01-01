using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>構文木上の一箇所に適用できる変異の候補</summary>
/// <remarks>構文 node と変換の関数を参照で持ち内容の等しさを決められないので値でなく個体としての比較</remarks>
/// <param name="target">変異元となる元の構文木上の node</param>
/// <param name="operatorName">候補を生成した演算子の名前</param>
/// <param name="replacementText">報告に載せる変異後のコード断片</param>
/// <param name="inStaticContext">static 初期化文脈にあるか</param>
[Closed]
public abstract class MutationCandidate(
    SyntaxNode target,
    string operatorName,
    string replacementText,
    bool inStaticContext
)
{
    /// <summary>変異元となる元の構文木上の node</summary>
    public SyntaxNode Target { get; } = target;

    /// <summary>候補を生成した演算子の名前</summary>
    public string OperatorName { get; } = operatorName;

    /// <summary>報告に載せる変異後のコード断片</summary>
    public string ReplacementText { get; } = replacementText;

    /// <summary>static 初期化文脈にあるか</summary>
    public bool InStaticContext { get; } = inStaticContext;

    /// <summary>報告上の位置と元コードに使う構文 node</summary>
    public SyntaxNode ReportTarget { get; init; } = target;

    /// <summary>文脈への正規化の前に演算子が生成した候補(正規化で作り直していなければ不在)</summary>
    /// <remarks>単体の source 編集と鍵の導出元は schemata の織り込み方によらないこの候補</remarks>
    public MutationCandidate? Origin { get; init; }

    /// <summary>到達しないコードと空の block を残さずに同じ振る舞いを書くための元の文書への編集の導出(別の書き方が無い候補では不在)</summary>
    /// <remarks>演算子の編集を build が拒否したときだけ使うので要るまで導出を保留</remarks>
    internal Func<TextChange?>? Rephrase { get; init; }

    /// <summary>
    /// 式を別の式へ置き換える候補
    /// 三項演算子の schemata への織り込み
    /// </summary>
    /// <param name="expression">変異元の式</param>
    /// <param name="apply">変異元の式から変異後の式を作る変換</param>
    /// <param name="operatorName">候補を生成した演算子の名前</param>
    /// <param name="replacementText">報告に載せる変異後のコード断片</param>
    /// <param name="inStaticContext">static 初期化文脈にあるか</param>
    public sealed class ExpressionSwap(
        ExpressionSyntax expression,
        Func<ExpressionSyntax, ExpressionSyntax> apply,
        string operatorName,
        string replacementText,
        bool inStaticContext
    ) : MutationCandidate(expression, operatorName, replacementText, inStaticContext)
    {
        /// <summary>変異元の式</summary>
        public ExpressionSyntax Expression { get; } = expression;

        /// <summary>変異元の式から変異後の式を作る変換</summary>
        public Func<ExpressionSyntax, ExpressionSyntax> Apply { get; } = apply;

        /// <summary>式の三項化で束縛を壊す可能性の許容可否</summary>
        public bool AllowsExpressionHazard { get; init; }

        /// <summary>式内の真偽反転による宣言束縛範囲の維持可否</summary>
        public bool UsesInlineBooleanToggle { get; init; }

        /// <summary>三項化が単体置換と異なる束縛を持ち得る場合の理由</summary>
        public string? SourceOnlyReason { get; init; }
    }

    /// <summary>
    /// 文を別の文へ置き換える候補
    /// if の分岐の schemata への織り込み
    /// </summary>
    /// <param name="statement">変異元の文</param>
    /// <param name="apply">子孫の schemata 化が済んだ文から変異後の文を作る変換</param>
    /// <param name="operatorName">候補を生成した演算子の名前</param>
    /// <param name="replacementText">報告に載せる変異後のコード断片</param>
    /// <param name="inStaticContext">static 初期化文脈にあるか</param>
    public sealed class StatementSwap(
        StatementSyntax statement,
        Func<StatementSyntax, StatementSyntax> apply,
        string operatorName,
        string replacementText,
        bool inStaticContext
    ) : MutationCandidate(statement, operatorName, replacementText, inStaticContext)
    {
        /// <summary>変異元の文</summary>
        public StatementSyntax Statement { get; } = statement;

        /// <summary>子孫の schemata 化が済んだ文から変異後の文を作る変換</summary>
        public Func<StatementSyntax, StatementSyntax> Apply { get; } = apply;

        /// <summary>単体ソースでは制御用の空ブロックを置かずに文リストから取り除く変異</summary>
        internal bool OmitFromSourceList { get; init; }
    }

    /// <summary>member 本体の先頭で早期脱出させる候補</summary>
    /// <param name="body">変異元の本体 block</param>
    /// <param name="guard">本体先頭へ挿す脱出文</param>
    /// <param name="operatorName">候補を生成した演算子の名前</param>
    /// <param name="replacementText">報告に載せる変異後のコード断片</param>
    /// <param name="inStaticContext">static 初期化文脈にあるか</param>
    public sealed class BodyGuard(
        BlockSyntax body,
        StatementSyntax guard,
        string operatorName,
        string replacementText,
        bool inStaticContext
    ) : MutationCandidate(body, operatorName, replacementText, inStaticContext)
    {
        /// <summary>変異元の本体 block</summary>
        public BlockSyntax Body { get; } = body;

        /// <summary>本体先頭へ挿す脱出文</summary>
        public StatementSyntax Guard { get; } = guard;
    }

    /// <summary>
    /// 値を返さない式本体の式を置き換える候補
    /// block に開いた if の分岐への織り込み
    /// </summary>
    /// <param name="owner">式本体を持つ member か lambda</param>
    /// <param name="apply">子孫の schemata 化が済んだ本体の式から変異後の式を作る変換</param>
    /// <param name="operatorName">候補を生成した演算子の名前</param>
    /// <param name="replacementText">報告に載せる変異後のコード断片</param>
    /// <param name="inStaticContext">static 初期化文脈にあるか</param>
    public sealed class VoidArrowSwap(
        SyntaxNode owner,
        Func<ExpressionSyntax, ExpressionSyntax> apply,
        string operatorName,
        string replacementText,
        bool inStaticContext
    ) : MutationCandidate(owner, operatorName, replacementText, inStaticContext)
    {
        /// <summary>式本体を持つ member か lambda</summary>
        public SyntaxNode Owner { get; } = owner;

        /// <summary>子孫の schemata 化が済んだ本体の式から変異後の式を作る変換</summary>
        public Func<ExpressionSyntax, ExpressionSyntax> Apply { get; } = apply;
    }
}
