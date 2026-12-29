#if DEBUG
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Molo.App;

// Debug builds only: lets the tests drive the window. Only this user may connect.
static class DevPipe {
    public static void Start(MainWindow window) => _ = Task.Run(async () => {
        try { await Serve(window); } catch (Exception e) { App.Log("pipe: " + e); }
    });

    static async Task Serve(MainWindow window) {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        while (true) {
            using var pipe = NamedPipeServerStreamAcl.Create("molo-dev", PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            await pipe.WaitForConnectionAsync();
            try {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
                var command = await reader.ReadLineAsync() ?? "";
                var (verb, rest) = command.IndexOf(' ') is var at and > 0 ? (command[..at], command[(at + 1)..]) : (command, "");
                object answer = verb switch {
                    "open" => await OnUi(window, () => Task.FromResult<object>(window.OpenByName(rest))),
                    "key" => await OnUi(window, () => Task.FromResult<object>(window.Do(rest))),
                    "type" => await OnUi(window, () => { window.Type(rest.Replace("\\r", "\r")); return Task.FromResult<object>(true); }),
                    "screen" => await OnUi(window, async () => (object)await window.Screen()),
                    "js" => await OnUi(window, async () => (object)await window.Eval(rest)),
                    "dialog" => await OnUi(window, () => Task.FromResult(Dialog())),
                    "press" => await OnUi(window, () => Task.FromResult<object>(Press(rest))),
                    "fill" => await OnUi(window, () => Task.FromResult<object>(Fill(rest))),
                    // tunnel on|off <name>
                    "tunnel" => await OnUi(window, () => Task.FromResult<object>(window.SwitchTunnel(rest[(rest.IndexOf(' ') + 1)..], rest.StartsWith("on")))),
                    "combo" => await OnUi(window, () => Task.FromResult<object>(Combo(rest))),
                    "click" => await OnUi(window, () => Task.FromResult<object>(Click(window, rest))),
                    // go local|remote <path>, pick local|remote <a|b>, fkey F5
                    "go" or "pick" => await OnUi(window, () => window.Files(verb, rest)),
                    "fkey" => await OnUi(window, () => window.Files("press", rest)),
                    _ => await OnUi(window, () => Task.FromResult(window.State())),
                };
                await writer.WriteLineAsync(JsonSerializer.Serialize(answer));
            } catch (IOException) { }
        }
    }

    static IEnumerable<DependencyObject> Tree(DependencyObject root) {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var d in Tree(VisualTreeHelper.GetChild(root, i)))
                yield return d;
    }

    static IEnumerable<DependencyObject> DialogTree() {
        var dialog = Dialogs.Current;
        if (dialog == null)
            return [];
        return VisualTreeHelper.GetOpenPopupsForXamlRoot(dialog.XamlRoot).SelectMany(p => Tree(p.Child));
    }

    static object Dialog() {
        var dialog = Dialogs.Current;
        if (dialog == null)
            return new { open = false };
        return new {
            open = true,
            title = dialog.Title?.ToString(),
            text = DialogTree().OfType<TextBlock>().Select(t => t.Text).Where(t => t.Length > 0).Distinct().ToArray(),
        };
    }

    // "primary", "secondary" or "close", as if clicked.
    static bool Press(string which) {
        var name = which switch { "primary" => "PrimaryButton", "secondary" => "SecondaryButton", _ => "CloseButton" };
        var button = DialogTree().OfType<Button>().FirstOrDefault(b => b.Name == name);
        if (button == null)
            return false;
        (new ButtonAutomationPeer(button) as IInvokeProvider).Invoke();
        return true;
    }

    // A visible button in the window whose text is this, as if clicked.
    static bool Click(MainWindow window, string text) {
        var button = Tree(window.Content).OfType<Button>().FirstOrDefault(b =>
            b.Visibility == Visibility.Visible && b.ActualWidth > 0 && (b.Content as string == text || Tree(b).OfType<TextBlock>().Any(t => t.Text == text)));
        if (button == null)
            return false;
        (new ButtonAutomationPeer(button) as IInvokeProvider).Invoke();
        return true;
    }

    // "<n> <text>": types into the dialog's n-th text field or password box.
    static bool Fill(string what) {
        var at = what.IndexOf(' ');
        var n = int.Parse(at < 0 ? what : what[..at]);
        var text = at < 0 ? "" : what[(at + 1)..];
        var fields = DialogTree().Where(d => d is TextBox or PasswordBox).ToList();
        if (n >= fields.Count)
            return false;
        if (fields[n] is TextBox box) box.Text = text; else ((PasswordBox)fields[n]).Password = text;
        return true;
    }

    // "<n> <index>": picks in the dialog's n-th combo box.
    static bool Combo(string what) {
        var parts = what.Split(' ');
        var boxes = DialogTree().OfType<ComboBox>().ToList();
        var n = int.Parse(parts[0]);
        if (n >= boxes.Count)
            return false;
        boxes[n].SelectedIndex = int.Parse(parts[1]);
        return true;
    }

    static Task<object> OnUi(MainWindow window, Func<Task<object>> work) {
        var done = new TaskCompletionSource<object>();
        window.DispatcherQueue.TryEnqueue(async () => {
            try { done.SetResult(await work()); } catch (Exception e) { done.SetResult(new { error = e.Message }); }
        });
        return done.Task;
    }
}
#endif
