using System.Text.Encodings.Web;
using System.Text.Json;

namespace Mutation.Cli.Commands;

/// <summary>保存済みの検査結果を単一のオフライン文書として読むための command</summary>
public static class HtmlCommand
{
    /// <summary>ネットワーク接続やテストの再実行を必要としない HTML の標準出力</summary>
    /// <param name="report">検査で生成した mutation-report.json の path</param>
    /// <returns>表示できた場合は0で読み込みに失敗した場合は1</returns>
    public static int Run(string report)
    {
        try
        {
            using var stream = File.OpenRead(report);
            using var json = JsonDocument.Parse(stream);
            Write(Console.Out, json.RootElement);
            return 0;
        }
        catch (Exception error)
            when (error
                    is IOException
                        or UnauthorizedAccessException
                        or JsonException
                        or InvalidOperationException
                        or KeyNotFoundException
                        or FormatException
            )
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    /// <summary>走行の完否とファイル別の変異の表示</summary>
    private static void Write(TextWriter writer, JsonElement report)
    {
        var files = report.GetProperty("files").EnumerateObject();
        writer.WriteLine(
            "<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta http-equiv=Content-Security-Policy content=\"default-src 'none'; style-src 'unsafe-inline'\"><title>Mutation report</title><style>:root{color-scheme:light dark}body{font:1rem/1.5 system-ui;max-width:72rem;margin:1rem auto;padding:0 1rem;overflow-wrap:anywhere}summary{cursor:pointer;padding:.25rem}pre{white-space:pre-wrap;padding:.4rem;border-inline-start:.2rem solid}dd{margin-inline-start:1rem}</style><main><h1>Mutation report</h1>"
        );
        if (report.TryGetProperty("run", out var run))
        {
            Field(writer, "Run state", run.GetProperty("state").GetString());
            if (run.TryGetProperty("failureReasons", out var failures))
            {
                foreach (var failure in failures.EnumerateObject())
                {
                    Field(writer, failure.Name, failure.Value.GetString());
                }
            }

            if (run.TryGetProperty("emptyTargets", out var empties))
            {
                foreach (var empty in empties.EnumerateArray())
                {
                    Field(
                        writer,
                        empty.GetProperty("target").GetString()!,
                        $"no mutants: {empty.GetProperty("reason").GetString()}"
                    );
                }
            }
        }

        var any = false;
        foreach (var file in files)
        {
            any = true;
            writer.Write("<section><h2>");
            HtmlEncoder.Default.Encode(writer, file.Name);
            writer.WriteLine("</h2>");
            foreach (var mutant in file.Value.GetProperty("mutants").EnumerateArray())
            {
                WriteMutant(writer, mutant);
            }

            writer.WriteLine("</section>");
        }

        if (!any)
        {
            writer.WriteLine("<p>No mutants were reported.</p>");
        }

        writer.WriteLine("</main></html>");
    }

    /// <summary>一つの変異の位置と置換と検出の根拠</summary>
    private static void WriteMutant(TextWriter writer, JsonElement mutant)
    {
        var start = mutant.GetProperty("location").GetProperty("start");
        writer.Write("<details><summary>");
        HtmlEncoder.Default.Encode(
            writer,
            $"{Text(mutant, "status")} · {Text(mutant, "mutatorName")} · {start.GetProperty("line").GetInt32()}:{start.GetProperty("column").GetInt32()} · {Text(mutant, "id")}"
        );
        writer.WriteLine("</summary>");
        Field(writer, "Original", Text(mutant, "original"));
        Field(writer, "Replacement", Text(mutant, "replacement"));
        Field(writer, "Reason", Text(mutant, "statusReason"));
        Field(writer, "Reference key", Text(mutant, "referenceKey"));
        if (mutant.TryGetProperty("killedBy", out var killers) && killers.GetArrayLength() > 0)
        {
            writer.WriteLine("<p>Detected by</p><ul>");
            foreach (var uid in killers.EnumerateArray())
            {
                writer.Write("<li><code>");
                HtmlEncoder.Default.Encode(writer, uid.GetString() ?? "");
                writer.WriteLine("</code></li>");
            }

            writer.WriteLine("</ul>");
        }

        writer.WriteLine("</details>");
    }

    /// <summary>他の互換 reporter には存在しないことのある表示用の文字列</summary>
    private static string? Text(JsonElement value, string key) =>
        value.TryGetProperty(key, out var text) ? text.GetString() : null;

    /// <summary>入力に含まれるコードを markup として実行しない値の表示</summary>
    private static void Field(TextWriter writer, string label, string? text)
    {
        if (text is null)
        {
            return;
        }

        writer.Write("<dl><dt>");
        HtmlEncoder.Default.Encode(writer, label);
        writer.Write("</dt><dd><pre>");
        HtmlEncoder.Default.Encode(writer, text);
        writer.WriteLine("</pre></dd></dl>");
    }
}
