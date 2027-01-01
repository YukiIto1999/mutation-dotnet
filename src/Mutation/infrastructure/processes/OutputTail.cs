using System.Text;

namespace Mutation.Infrastructure.Processes;

/// <summary>子 process が出力する一連の行の末尾を上限付きで残す記録</summary>
/// <remarks>複数の読み手が同じ記録へ同時に書いてよい仕組み</remarks>
/// <param name="length">残す末尾の文字数</param>
internal sealed class OutputTail(int length)
{
    /// <summary>
    /// 末尾を含む記録
    /// 上限の二倍に達するまでは先頭を捨てない記録
    /// </summary>
    private readonly StringBuilder text = new();

    /// <summary>読んだ一行の追加</summary>
    /// <param name="line">行(stream の終端なら不在)</param>
    public void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (text)
        {
            text.AppendLine(line);
            if (text.Length > length * 2)
            {
                text.Remove(0, text.Length - length);
            }
        }
    }

    /// <summary>それまでに受けた出力の末尾</summary>
    /// <returns>上限以下の文字列</returns>
    public string Read()
    {
        lock (text)
        {
            return text.ToString(Math.Max(0, text.Length - length), Math.Min(text.Length, length));
        }
    }
}
