using ConsoleAppFramework;
using Mutation.Cli.Commands;

var app = ConsoleApp.Create();
app.Add("run", RunCommand.Run);
app.Add("reference", ReferenceCommand.Run);
app.Add("changed-lines", ChangedLinesCommand.Run);
app.Add("html", HtmlCommand.Run);
await app.RunAsync(args);
return Environment.ExitCode;
