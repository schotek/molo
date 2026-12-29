using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Molo.Ssh;
using Molo.Store;
using static Molo.Text.Tr;

namespace Molo.App;

// Windows shows one dialog at a time, so they wait their turn.
static class Dialogs {
    static readonly SemaphoreSlim turn = new(1, 1);
    public static int Open { get; private set; }

    public static ContentDialog? Current { get; private set; }

    public static async Task<ContentDialogResult> Show(ContentDialog dialog, XamlRoot root) {
        await turn.WaitAsync();
        try {
            Open++;
            Current = dialog;
            dialog.XamlRoot = root;
            dialog.Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
            if (root.Content is FrameworkElement f)
                dialog.RequestedTheme = f.ActualTheme;
            return await dialog.ShowAsync();
        } finally {
            Open--;
            Current = null;
            turn.Release();
        }
    }

    public static TextBlock Paragraph(string text, bool secondary = false) {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (secondary)
            block.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        return block;
    }

    public static TextBlock Mono(string text, bool strong = false) => new() {
        Text = text, FontFamily = new FontFamily("Cascadia Mono, Consolas"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
    };

    public static async Task<bool> Ask(XamlRoot root, string question, string button) {
        var dialog = new ContentDialog {
            Content = Paragraph(question), PrimaryButtonText = button, CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
        };
        return await Show(dialog, root) == ContentDialogResult.Primary;
    }

    public static async Task Tell(XamlRoot root, string text) =>
        await Show(new ContentDialog { Content = Paragraph(text), CloseButtonText = T("OK"), DefaultButton = ContentDialogButton.Close }, root);

    // A file's name comes picked without its extension, as Explorer has it.
    public static async Task<string?> AskName(XamlRoot root, string title, string name, string button, bool file = false) {
        var box = new TextBox { Text = name, MinWidth = 320 };
        var dot = file ? name.LastIndexOf('.') : -1;
        box.Loaded += (_, _) => {
            if (dot > 0)
                box.Select(0, dot);
            else
                box.SelectAll();
        };
        var dialog = new ContentDialog {
            Title = title, Content = box, PrimaryButtonText = button, CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.IsPrimaryButtonEnabled = name.Trim().Length > 0;
        return await Show(dialog, root) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    // The file ssh-keygen -lf would read on the server, for comparing.
    public static string ServerKeyFile(string keyType) {
        var kind = keyType switch {
            "ssh-ed25519" => "ed25519",
            _ when keyType.StartsWith("ecdsa", StringComparison.Ordinal) => "ecdsa",
            "ssh-dss" => "dsa",
            _ => "rsa",
        };
        return $"/etc/ssh/ssh_host_{kind}_key.pub";
    }

    static StackPanel Print(string type, string fingerprint, bool strong = false) {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = type, FontSize = 11, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        panel.Children.Add(Mono(fingerprint, strong));
        return panel;
    }

    // The key a server is known by and the one it shows now. Dismissing it
    // leaves the known one in place.
    public static async Task<bool> ChangedKey(XamlRoot root, HostKeyChangedException key, string hostName) {
        var content = new StackPanel { Spacing = 12, MaxWidth = 460 };
        content.Children.Add(Paragraph(key.Revoked
            ? T("This key is on the list of revoked ones. Molo won't connect with it.")
            : T("That is normal after the server was reinstalled or replaced. If you don't know of anything like that, somebody may have put another server in its place, to get your password.")));
        if (key.Known.Count > 0) {
            content.Children.Add(new TextBlock { Text = T("Known until now"), FontWeight = FontWeights.SemiBold });
            foreach (var known in key.Known)
                content.Children.Add(Print(known.KeyType, KnownHosts.Fingerprint(known.Key)));
        }
        content.Children.Add(new TextBlock { Text = T("Shown now"), FontWeight = FontWeights.SemiBold });
        content.Children.Add(Print(key.KeyType, key.Fingerprint, strong: true));
        content.Children.Add(Paragraph(T("To be sure, run this on the server itself, such as in its provider's console, and compare: %1", "ssh-keygen -lf " + ServerKeyFile(key.KeyType)), secondary: true));
        var dialog = new ContentDialog {
            Title = T("%1 has another key", hostName), Content = new ScrollViewer { Content = content },
            CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
        };
        if (!key.Revoked)
            dialog.PrimaryButtonText = T("Trust the new key and connect");
        return await Show(dialog, root) == ContentDialogResult.Primary;
    }

    public enum HostOutcome { Cancelled, Saved, DeleteRequested }

    // Adds a host, or changes or deletes one.
    public static async Task<(HostOutcome Outcome, string Id)> EditHost(XamlRoot root, HostBook book, string id) {
        var info = book.Info(id);
        var host = info.Host;
        var isNew = id.Length == 0;
        TextBox Field(string placeholder, string text) => new() { PlaceholderText = placeholder, Text = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        var name = Field(T("Name"), host.Label);
        var address = Field(T("Address"), host.Address);
        var port = Field(T("Port"), isNew ? "22" : host.Port.ToString());
        port.Width = 96;
        port.BeforeTextChanging += (_, e) => e.Cancel = e.NewText.Any(c => !char.IsAsciiDigit(c)) || e.NewText.Length > 5;
        var user = Field(T("User"), host.Username);
        var password = new PasswordBox { PlaceholderText = info.HasPassword ? T("New password (empty keeps the stored one)") : T("Password") };
        var everywhere = new CheckBox { Content = N("Change it for %Ln other hosts with the same login too", info.SharedWith), Visibility = Visibility.Collapsed };
        password.PasswordChanged += (_, _) => everywhere.Visibility = info.SharedWith > 0 && password.Password.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var folder = new ComboBox { IsEditable = true, PlaceholderText = T("Folder (may be empty)"), HorizontalAlignment = HorizontalAlignment.Stretch, Text = host.Folder };
        foreach (var f in book.Folders)
            folder.Items.Add(f);
        var ai = new CheckBox { Content = T("Allow AI to use it (MCP)"), IsChecked = host.Ai };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };

        var where = new Grid { ColumnSpacing = 12 };
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        where.Children.Add(address);
        Grid.SetColumn(port, 1);
        where.Children.Add(port);
        var content = new StackPanel { Spacing = 12, Width = 420 };
        foreach (var e in new UIElement[] { name, where, user, password, everywhere, folder, ai, message })
            content.Children.Add(e);

        var dialog = new ContentDialog {
            Title = isNew ? T("New host") : T("Edit host"), Content = content,
            PrimaryButtonText = T("Save"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        if (!isNew)
            dialog.SecondaryButtonText = T("Delete");
        var saved = id;
        dialog.PrimaryButtonClick += async (d, e) => {
            var deferral = e.GetDeferral();
            var fields = new HostFields(id, name.Text, address.Text, port.Text, user.Text, ai.IsChecked == true, folder.Text ?? "");
            var typed = password.Password;
            var all = everywhere.Visibility == Visibility.Visible && everywhere.IsChecked == true;
            var problem = HostBook.Problem(fields, typed);
            if (problem == null) {
                d.IsPrimaryButtonEnabled = false;
                try {
                    saved = await Task.Run(() => book.SaveHost(fields, typed, all));
                } catch (StoreException error) {
                    problem = error.Message;
                }
                d.IsPrimaryButtonEnabled = true;
            }
            if (problem != null) {
                message.Text = problem;
                message.Visibility = Visibility.Visible;
                e.Cancel = true;
            }
            deferral.Complete();
        };
        dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
        var result = await Show(dialog, root);
        // The password isn't kept around in a closed dialog.
        password.Password = "";
        return result switch {
            ContentDialogResult.Primary => (HostOutcome.Saved, saved),
            ContentDialogResult.Secondary => (HostOutcome.DeleteRequested, id),
            _ => (HostOutcome.Cancelled, id),
        };
    }
}

static class TunnelDialog {
    // Adds a tunnel, or changes or deletes one.
    public static async Task<(Dialogs.HostOutcome Outcome, string Id)> Edit(XamlRoot root, HostBook book, string id) {
        var tunnel = book.TunnelOrNew(id);
        var isNew = id.Length == 0;
        TextBox Field(string placeholder, string text) => new() { PlaceholderText = placeholder, Text = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        TextBox PortField(int port) {
            var box = Field(T("Port"), port > 0 ? port.ToString() : "");
            box.Width = 96;
            box.BeforeTextChanging += (_, e) => e.Cancel = e.NewText.Any(c => !char.IsAsciiDigit(c)) || e.NewText.Length > 5;
            return box;
        }
        TextBlock Caption(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Margin = new Thickness(0, 4, 0, -6) };
        Grid Row(TextBox address, TextBox port) {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(address);
            Grid.SetColumn(port, 1);
            row.Children.Add(port);
            return row;
        }
        var name = Field(T("Name"), tunnel.Label);
        var hosts = book.Store.Hosts;
        var host = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Header = T("Through the host") };
        foreach (var h in hosts)
            host.Items.Add(h.Name);
        host.SelectedIndex = hosts.FindIndex(h => h.Id == tunnel.Host);
        var direction = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        direction.Items.Add(T("Opens on this computer, leads to the server's side"));
        direction.Items.Add(T("Opens on the server, leads to this computer's side"));
        direction.SelectedIndex = tunnel.Remote ? 1 : 0;
        var unverified = Dialogs.Paragraph(T("Nobody has confirmed which way this one goes. Saving it settles that."));
        unverified.Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
        unverified.Visibility = tunnel.Unverified ? Visibility.Visible : Visibility.Collapsed;
        var bindCaption = Caption("");
        var bindAddress = Field(T("Address"), tunnel.BindAddress);
        var bindPort = PortField(tunnel.BindPort);
        var targetCaption = Caption("");
        var targetAddress = Field(T("Address"), tunnel.TargetAddress);
        var targetPort = PortField(tunnel.TargetPort);
        var browser = new CheckBox { Content = T("Open it in the browser once it is on"), IsChecked = tunnel.Browser };
        void Directed() {
            var remote = direction.SelectedIndex == 1;
            bindCaption.Text = remote ? T("Opens on the server at") : T("Opens on this computer at");
            targetCaption.Text = remote ? T("Leads to, as seen from this computer") : T("Leads to, as seen from the server");
            // The other way, there is nothing on this computer to open.
            browser.Visibility = remote ? Visibility.Collapsed : Visibility.Visible;
        }
        direction.SelectionChanged += (_, _) => Directed();
        Directed();
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };
        var content = new StackPanel { Spacing = 12, Width = 420 };
        foreach (var e in new UIElement[] { name, host, direction, unverified, bindCaption, Row(bindAddress, bindPort), targetCaption, Row(targetAddress, targetPort), browser, message })
            content.Children.Add(e);
        var dialog = new ContentDialog {
            Title = isNew ? T("New tunnel") : T("Edit tunnel"), Content = new ScrollViewer { Content = content },
            PrimaryButtonText = T("Save"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        if (!isNew)
            dialog.SecondaryButtonText = T("Delete");
        var saved = id;
        dialog.PrimaryButtonClick += async (d, e) => {
            var deferral = e.GetDeferral();
            var fields = new TunnelFields(id, name.Text, host.SelectedIndex < 0 ? "" : hosts[host.SelectedIndex].Id, direction.SelectedIndex == 1,
                bindAddress.Text, bindPort.Text, targetAddress.Text, targetPort.Text, browser.IsChecked == true);
            var problem = book.TunnelProblem(fields);
            if (problem == null) {
                d.IsPrimaryButtonEnabled = false;
                try {
                    saved = await Task.Run(() => book.SaveTunnel(fields));
                } catch (StoreException error) {
                    problem = error.Message;
                }
                d.IsPrimaryButtonEnabled = true;
            }
            if (problem != null) {
                message.Text = problem;
                message.Visibility = Visibility.Visible;
                e.Cancel = true;
            }
            deferral.Complete();
        };
        dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
        return await Dialogs.Show(dialog, root) switch {
            ContentDialogResult.Primary => (Dialogs.HostOutcome.Saved, saved),
            ContentDialogResult.Secondary => (Dialogs.HostOutcome.DeleteRequested, id),
            _ => (Dialogs.HostOutcome.Cancelled, id),
        };
    }
}

// What only the user can answer while Molo logs in, asked in the window.
// Called off the UI thread, which waits for the answer.
sealed class WindowPrompts(Window window) : ILoginPrompts {
    T Ask<T>(Func<XamlRoot, Task<T>> show) {
        var answer = new TaskCompletionSource<T>();
        window.DispatcherQueue.TryEnqueue(async () => {
            try {
                answer.SetResult(await show(window.Content.XamlRoot));
            } catch (Exception e) {
                answer.SetException(e);
            }
        });
        return answer.Task.GetAwaiter().GetResult();
    }

    static async Task<string?> Secret(XamlRoot root, string title, string text, string button) {
        var box = new PasswordBox { MinWidth = 320 };
        var content = new StackPanel { Spacing = 12 };
        if (text.Length > 0)
            content.Children.Add(Dialogs.Paragraph(text));
        content.Children.Add(box);
        var dialog = new ContentDialog { Title = title, Content = content, PrimaryButtonText = button, CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary };
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        var result = await Dialogs.Show(dialog, root);
        var typed = box.Password;
        box.Password = "";
        return result == ContentDialogResult.Primary ? typed : null;
    }

    public string? Password(string user, string host) =>
        Ask(root => Secret(root, T("Password for %1", user + "@" + host), "", T("Log in")));

    public string? Passphrase(string keyFile) =>
        Ask(root => Secret(root, T("The key is locked"), T("Passphrase for %1", keyFile), T("Unlock")));

    // keyboard-interactive: a second factor, or whatever the server asks.
    public string[]? Questions(string name, string instruction, IReadOnlyList<Prompt> prompts) => Ask(async root => {
        var content = new StackPanel { Spacing = 12, MinWidth = 320 };
        if (instruction.Trim().Length > 0)
            content.Children.Add(Dialogs.Paragraph(instruction.Trim()));
        var fields = new List<Func<string>>();
        foreach (var prompt in prompts) {
            if (prompt.Echo) {
                var box = new TextBox { Header = prompt.Text.Trim(), IsSpellCheckEnabled = false };
                fields.Add(() => box.Text);
                content.Children.Add(box);
            } else {
                var box = new PasswordBox { Header = prompt.Text.Trim() };
                fields.Add(() => box.Password);
                content.Children.Add(box);
            }
        }
        var dialog = new ContentDialog {
            Title = name.Trim().Length > 0 ? name.Trim() : T("The server asks"), Content = content,
            PrimaryButtonText = T("Send"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Opened += (_, _) => (content.Children.OfType<Control>().FirstOrDefault())?.Focus(FocusState.Programmatic);
        return await Dialogs.Show(dialog, root) == ContentDialogResult.Primary ? fields.Select(f => f()).ToArray() : null;
    });

    public bool NewHostKey(string host, int port, string keyType, string fingerprint) => Ask(async root => {
        var content = new StackPanel { Spacing = 12, MaxWidth = 460 };
        content.Children.Add(Dialogs.Paragraph(T("Molo hasn't connected to this server before, so it can't tell that it is the right one. It shows this key:")));
        var print = new StackPanel();
        print.Children.Add(new TextBlock { Text = keyType, FontSize = 11, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        print.Children.Add(Dialogs.Mono(fingerprint, strong: true));
        content.Children.Add(print);
        content.Children.Add(Dialogs.Paragraph(T("To be sure, run this on the server itself, such as in its provider's console, and compare: %1", "ssh-keygen -lf " + Dialogs.ServerKeyFile(keyType)), secondary: true));
        var dialog = new ContentDialog {
            Title = T("First connection to %1", KnownHosts.NameOf(host, port)), Content = content,
            PrimaryButtonText = T("Trust it and connect"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        return await Dialogs.Show(dialog, root) == ContentDialogResult.Primary;
    });
}
