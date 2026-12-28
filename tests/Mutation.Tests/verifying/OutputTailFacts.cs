using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process の出力の末尾の記録の検査</summary>
public sealed class OutputTailFacts
{
    /// <summary>stream の終端の通知は行に数えず、読んだ行だけを残すこと</summary>
    [Test]
    public async Task The_end_of_a_stream_adds_no_line()
    {
        var tail = new OutputTail(100);

        tail.Append("error");
        tail.Append(null);

        await Assert.That(tail.Read()).IsEqualTo("error" + Environment.NewLine);
    }
}
