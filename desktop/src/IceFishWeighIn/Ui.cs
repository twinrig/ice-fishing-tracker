using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace IceFishWeighIn;

/// <summary>Small helpers for the code-built tabs and dialogs.</summary>
static class Ui
{
    public static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#15803d"));
    public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#b91c1c"));
    public static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#b45309"));
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#475569"));
    public static readonly IBrush Line = new SolidColorBrush(Color.Parse("#cbd5e1"));

    public static TextBlock Text(string? s, double size = 14, bool bold = false, IBrush? fg = null, bool wrap = true) => new()
    {
        Text = s ?? "", FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        Foreground = fg ?? Brushes.Black, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };
    public static TextBlock H(string s) => Text(s, 18, true);
    public static TextBlock Hint(string s) => Text(s, 12, fg: Muted);
    public static TextBlock Msg() => Text("", 13);
    public static void Say(TextBlock t, string? s, bool ok = true) { t.Text = s ?? ""; t.Foreground = ok ? Ok : Bad; }

    public static Button Btn(string s, Action? click = null, string? cls = null)
    {
        var b = new Button { Content = s, Padding = new Thickness(12, 6) };
        if (cls != null) b.Classes.Add(cls);
        if (click != null) b.Click += (_, _) => click();
        return b;
    }
    public static Button Btn(string s, Func<Task> click, string? cls = null)
    {
        var b = Btn(s, (Action?)null, cls);
        b.Click += async (_, _) => { b.IsEnabled = false; try { await click(); } catch (Exception e) { Log.Write("UI: " + e); } finally { b.IsEnabled = true; } };
        return b;
    }
    public static Button Danger(Button b) { b.Background = new SolidColorBrush(Color.Parse("#b91c1c")); b.Foreground = Brushes.White; return b; }

    public static TextBox Box(string? text = null, string? watermark = null, double? width = null, bool multi = false, int maxLen = 0)
    {
        var t = new TextBox { Text = text, Watermark = watermark, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (width is double w) { t.Width = w; t.HorizontalAlignment = HorizontalAlignment.Left; }
        if (multi) t.MinHeight = 70;
        if (maxLen > 0) t.MaxLength = maxLen;
        return t;
    }

    public static StackPanel Field(string label, Control c, string? hint = null)
    {
        var s = new StackPanel { Spacing = 3 };
        s.Children.Add(Text(label, 13, true));
        s.Children.Add(c);
        if (hint != null) s.Children.Add(Hint(hint));
        return s;
    }

    public static StackPanel Row(params Control[] cs)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var c in cs) { c.VerticalAlignment = VerticalAlignment.Center; s.Children.Add(c); }
        return s;
    }
    public static WrapPanel Wrap(params Control[] cs)
    {
        var w = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in cs) { c.Margin = new Thickness(0, 0, 8, 6); c.VerticalAlignment = c is Button ? VerticalAlignment.Bottom : VerticalAlignment.Top; w.Children.Add(c); }
        return w;
    }
    public static StackPanel Col(double spacing = 8, params Control[] cs)
    {
        var s = new StackPanel { Spacing = spacing };
        foreach (var c in cs) s.Children.Add(c);
        return s;
    }

    public static Border Card(Control content, string? title = null, IBrush? border = null)
    {
        var inner = new StackPanel { Spacing = 10 };
        if (title != null) inner.Children.Add(H(title));
        inner.Children.Add(content);
        return new Border
        {
            Child = inner, BorderBrush = border ?? Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16), Background = Brushes.White, Margin = new Thickness(0, 0, 0, 12),
        };
    }

    public static ComboBox Combo(IEnumerable<KeyValuePair<string, string>> items, string? selected, double? width = null)
    {
        var list = items.Select(kv => new ComboBoxItem { Content = kv.Value, Tag = kv.Key }).ToList();
        var c = new ComboBox { ItemsSource = list, SelectedItem = list.FirstOrDefault(i => (string)i.Tag! == selected) ?? list.FirstOrDefault() };
        if (width is double w) c.Width = w;
        return c;
    }
    public static string? TagOf(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string;

    public static Border Chip(string text, string bg, string fg = "#0f172a") => new()
    {
        Background = new SolidColorBrush(Color.Parse(bg)), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1),
        Child = new TextBlock { Text = text, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse(fg)) }, VerticalAlignment = VerticalAlignment.Center,
    };

    public static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception e) { Log.Write("OpenUrl: " + e.Message); }
    }

    public static async Task<bool> SaveTextAsync(Visual from, string fileName, string text)
    {
        var top = TopLevel.GetTopLevel(from); if (top == null) return false;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = fileName, DefaultExtension = "csv", ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CSV file") { Patterns = ["*.csv"] }],
        });
        if (file == null) return false;
        await using var s = await file.OpenWriteAsync();
        s.SetLength(0);
        await using var w = new StreamWriter(s, new System.Text.UTF8Encoding(false));
        await w.WriteAsync(text);
        return true;
    }

    public static async Task<(string name, string text)?> OpenTextAsync(Visual from)
    {
        var top = TopLevel.GetTopLevel(from); if (top == null) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("CSV file") { Patterns = ["*.csv", "*.txt"] }, FilePickerFileTypes.All],
        });
        if (files.Count == 0) return null;
        await using var s = await files[0].OpenReadAsync();
        using var r = new StreamReader(s);
        return (files[0].Name, await r.ReadToEndAsync());
    }

    public static async Task CopyAsync(Visual from, string text)
    {
        var top = TopLevel.GetTopLevel(from);
        if (top?.Clipboard != null) await top.Clipboard.SetTextAsync(text);
    }
}
