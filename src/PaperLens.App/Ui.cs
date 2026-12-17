using System.Diagnostics;
using Microsoft.Maui.Controls.Shapes;

namespace PaperLens.App;

/// <summary>统一视觉风格与常用控件的构建助手（浅色专业风格：墨蓝文字 + 青绿强调色 + 白色卡片）。</summary>
public static class Ui
{
    public static readonly Color Bg = Color.FromArgb("#F2F5F7");
    public static readonly Color CardBg = Colors.White;
    public static readonly Color Ink = Color.FromArgb("#182F42");
    public static readonly Color InkSoft = Color.FromArgb("#334E63");
    public static readonly Color Muted = Color.FromArgb("#5B6B7A");
    public static readonly Color Accent = Color.FromArgb("#006963");
    public static readonly Color AccentDark = Color.FromArgb("#00504C");
    public static readonly Color AccentSoft = Color.FromArgb("#E3F1EF");
    public static readonly Color Sidebar = Color.FromArgb("#13293D");
    public static readonly Color SidebarMuted = Color.FromArgb("#9FB6C9");
    public static readonly Color Line = Color.FromArgb("#DCE4EA");
    public static readonly Color Danger = Color.FromArgb("#B42318");
    public static readonly Color DangerSoft = Color.FromArgb("#FDECEA");
    public static readonly Color Ok = Color.FromArgb("#1E7D4F");
    public static readonly Color OkSoft = Color.FromArgb("#E7F5EE");
    public static readonly Color Warn = Color.FromArgb("#8A5A00");
    public static readonly Color WarnSoft = Color.FromArgb("#FFF4D6");
    public static readonly Color InputBg = Color.FromArgb("#FAFCFD");
    public static readonly Color Placeholder = Color.FromArgb("#98A6B3");

    // ------------------------------------------------------------ 文本

    public static Label Title(string text, double size = 24) => new()
    {
        Text = text, FontSize = size, FontAttributes = FontAttributes.Bold, TextColor = Ink, LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label H2(string text) => new()
    {
        Text = text, FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Ink, LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label H3(string text) => new()
    {
        Text = text, FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Ink, LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label Sub(string text) => new()
    {
        Text = text, FontSize = 13, TextColor = Muted, LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label Body(string text, double size = 13.5, Color? color = null, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        TextColor = color ?? Ink,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
        LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label Caption(string text, Color? color = null) => new()
    {
        Text = text, FontSize = 12, TextColor = color ?? Muted, LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label Code(string text) => new()
    {
        Text = text, FontSize = 12, FontFamily = "Consolas", TextColor = InkSoft, LineBreakMode = LineBreakMode.WordWrap
    };

    // ------------------------------------------------------------ 容器

    public static Border Card(View content, Thickness? padding = null) => new()
    {
        BackgroundColor = CardBg,
        Stroke = Line,
        StrokeThickness = 1,
        StrokeShape = new RoundRectangle { CornerRadius = 12 },
        Padding = padding ?? new Thickness(18),
        Content = content
    };

    public static Border SoftCard(View content, Color soft, Thickness? padding = null) => new()
    {
        BackgroundColor = soft,
        Stroke = Colors.Transparent,
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = 10 },
        Padding = padding ?? new Thickness(14, 10),
        Content = content
    };

    public static Border Pill(string text, Color fg, Color bg) => new()
    {
        BackgroundColor = bg,
        Stroke = Colors.Transparent,
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = 11 },
        Padding = new Thickness(9, 3),
        VerticalOptions = LayoutOptions.Center,
        HorizontalOptions = LayoutOptions.Start,
        Content = new Label { Text = text, FontSize = 11.5, FontAttributes = FontAttributes.Bold, TextColor = fg }
    };

    public static BoxView Divider(double topBottom = 4) => new()
    {
        HeightRequest = 1, Color = Line, Margin = new Thickness(0, topBottom)
    };

    public static VerticalStackLayout VStack(double spacing, params IView?[] children)
    {
        var stack = new VerticalStackLayout { Spacing = spacing };
        foreach (var c in children)
            if (c is not null) stack.Add(c);
        return stack;
    }

    public static HorizontalStackLayout HStack(double spacing, params IView?[] children)
    {
        var stack = new HorizontalStackLayout { Spacing = spacing, VerticalOptions = LayoutOptions.Center };
        foreach (var c in children)
            if (c is not null) stack.Add(c);
        return stack;
    }

    public static Grid Columns(params GridLength[] widths)
    {
        var g = new Grid();
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition(w));
        return g;
    }

    // ------------------------------------------------------------ 按钮

    private static Button BaseButton(string text, Color bg, Color fg, Color border)
    {
        var b = new Button
        {
            Text = text,
            BackgroundColor = bg,
            TextColor = fg,
            BorderColor = border,
            BorderWidth = border == Colors.Transparent ? 0 : 1,
            CornerRadius = 8,
            FontSize = 13.5,
            FontAttributes = FontAttributes.Bold,
            Padding = new Thickness(16, 8),
            HeightRequest = 38,
            MinimumHeightRequest = 38,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center
        };
        return b;
    }

    public static Button Primary(string text, EventHandler? clicked = null)
    {
        var b = BaseButton(text, Accent, Colors.White, Colors.Transparent);
        if (clicked is not null) b.Clicked += clicked;
        return b;
    }

    public static Button Secondary(string text, EventHandler? clicked = null)
    {
        var b = BaseButton(text, AccentSoft, AccentDark, Color.FromArgb("#B9DCD7"));
        if (clicked is not null) b.Clicked += clicked;
        return b;
    }

    public static Button Ghost(string text, EventHandler? clicked = null)
    {
        var b = BaseButton(text, Colors.White, Ink, Line);
        if (clicked is not null) b.Clicked += clicked;
        return b;
    }

    public static Button DangerButton(string text, EventHandler? clicked = null)
    {
        var b = BaseButton(text, DangerSoft, Danger, Color.FromArgb("#F3C6C1"));
        if (clicked is not null) b.Clicked += clicked;
        return b;
    }

    public static Button Link(string text, EventHandler? clicked = null)
    {
        var b = new Button
        {
            Text = text,
            BackgroundColor = Colors.Transparent,
            TextColor = Accent,
            BorderWidth = 0,
            Padding = new Thickness(2, 0),
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 30,
            MinimumHeightRequest = 30,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center
        };
        if (clicked is not null) b.Clicked += clicked;
        return b;
    }

    public static Button Small(Button b)
    {
        b.FontSize = 12.5;
        b.HeightRequest = 32;
        b.MinimumHeightRequest = 32;
        b.Padding = new Thickness(12, 4);
        return b;
    }

    // ------------------------------------------------------------ 表单

    public static Entry Input(string placeholder = "", bool password = false) => new()
    {
        Placeholder = placeholder,
        PlaceholderColor = Placeholder,
        IsPassword = password,
        FontSize = 14,
        TextColor = Ink,
        BackgroundColor = InputBg,
        HeightRequest = 40,
        ClearButtonVisibility = password ? ClearButtonVisibility.Never : ClearButtonVisibility.WhileEditing
    };

    public static Border Field(string label, IView input, string? hint = null)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Add(new Label { Text = label, FontSize = 12.5, FontAttributes = FontAttributes.Bold, TextColor = InkSoft });
        if (input is not null) stack.Add(input);
        if (!string.IsNullOrWhiteSpace(hint)) stack.Add(Caption(hint!));
        return new Border
        {
            BackgroundColor = Colors.Transparent, Stroke = Colors.Transparent, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 0 }, Padding = new Thickness(0), Content = stack
        };
    }

    public static Border Banner(string text, Color fg, Color bg, out Label label)
    {
        label = new Label { Text = text, FontSize = 13, TextColor = fg, LineBreakMode = LineBreakMode.WordWrap };
        return new Border
        {
            BackgroundColor = bg,
            Stroke = Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 9 },
            Padding = new Thickness(14, 10),
            Content = label
        };
    }

    // ------------------------------------------------------------ 外部程序

    public static void OpenFolder(string dir)
    {
        try
        {
            if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dir}\"", UseShellExecute = true });
        }
        catch { /* 忽略外壳打开失败 */ }
    }

    public static void SelectInExplorer(string filePath)
    {
        try
        {
            if (System.IO.File.Exists(filePath))
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{filePath}\"", UseShellExecute = true });
            else OpenFolder(System.IO.Path.GetDirectoryName(filePath) ?? ".");
        }
        catch { /* 忽略外壳打开失败 */ }
    }

    public static void OpenFile(string filePath)
    {
        try
        {
            if (System.IO.File.Exists(filePath))
                Process.Start(new ProcessStartInfo { FileName = filePath, UseShellExecute = true });
        }
        catch { /* 忽略外壳打开失败 */ }
    }
}
