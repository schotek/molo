// molo-spike.exe: the console half of the package, reached by its alias.
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Windows.ApplicationModel;
using Windows.Storage;

var command = args.FirstOrDefault() ?? "status";
switch (command) {
case "config" when args.Length == 5:
    var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "spike.json");
    File.WriteAllText(path, JsonSerializer.Serialize(new { Host = args[1], Port = int.Parse(args[2]), User = args[3], Key = Path.GetFullPath(args[4]) }));
    Console.WriteLine("Written to " + path);
    return 0;
case "status" or "show" or "hide" or "quit" or "screen" or "type" or "js":
    try {
        using var pipe = new NamedPipeClientStream(".", "molo-spike", PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        pipe.Connect(2000);
        var writer = new StreamWriter(pipe, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
        using var reader = new StreamReader(pipe);
        writer.WriteLine(string.Join(' ', args));
        Console.WriteLine(reader.ReadLine());
        return 0;
    } catch (TimeoutException) {
        Console.Error.WriteLine("Molo isn't running.");
        return 1;
    }
case "mcp":
    // What an MCP client will see: JSON lines on stdin and stdout, nothing else on stdout,
    // "\n" and UTF-8 whatever the console thinks.
    var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
    var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
    string? line;
    while ((line = stdin.ReadLine()) != null) {
        using var doc = JsonDocument.Parse(line);
        var id = doc.RootElement.TryGetProperty("id", out var i) ? i.Clone() : default;
        stdout.WriteLine(JsonSerializer.Serialize(new {
            jsonrpc = "2.0", id,
            result = new { echo = doc.RootElement.GetProperty("method").GetString(), package = Package.Current.Id.FamilyName, localState = ApplicationData.Current.LocalFolder.Path, text = "Příliš žluťoučký kůň" },
        }));
    }
    return 0;
default:
    Console.Error.WriteLine("molo-spike config <host> <port> <user> <key> | status | show | quit | mcp");
    return 2;
}
