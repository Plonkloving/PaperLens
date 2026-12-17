using System.Diagnostics;
using Microsoft.Maui.Controls.Shapes;

namespace PaperLens.App;

/// <summary>
/// 统一视觉风格与常用控件的构建助手——Claude Desktop 风格：
/// 暖米色画布（#F7F6F2）+ 浅米色侧栏（#EFEDE6）+ 赤陶橙强调色（#C96442）+ 白色圆角卡片 + 衬线标题。
/// 保留全部既有方法签名，供既有视图平滑换肤。
/// </summary>
public static class Ui
{
    // ------------------------------------------------------------ 调色板（Claude Desktop 暖色调）
    public static readonly Color Bg = Color.FromArgb("#F7F6F2");
    public static readonly Color CardBg = Colors.White;
    public static readonly Color CardWarm = Color.FromArgb("#FCFBF8");
    public static readonly Color Ink = Color.FromArgb("#1F1E1D");
    public static readonly Color InkSoft = Color.FromArgb("#3D3A36");
    public static readonly Color Muted = Color.FromArgb("#6E6A63");
    public static readonly Color Accent = Color.FromArgb("#C96442");
    public static readonly Color AccentDark = Color.FromArgb("#A84F31");
    public static readonly Color AccentSoft = Color.FromArgb("#F6E8E0");
    public static readonly Color AccentLine = Color.FromArgb("#EAD3C5");
    public static readonly Color Sidebar = Color.FromArgb("#EFEDE6");
    public static readonly Color SidebarMuted = Color.FromArgb("#6E6A63");
    public static readonly Color SidebarLine = Color.FromArgb("#DDD8CC");
    public static readonly Color SidebarSelected = Color.FromArgb("#F6E8E0");
    public static readonly Color SidebarHover = Color.FromArgb("#E8E4DA");
    public static readonly Color Line = Color.FromArgb("#E4E0D6");
    public static readonly Color Danger = Color.FromArgb("#B42318");
    public static readonly Color DangerSoft = Color.FromArgb("#FDECEA");
    public static readonly Color DangerLine = Color.FromArgb("#F3C6C1");
    public static readonly Color Ok = Color.FromArgb("#2F7D4F");
    public static readonly Color OkSoft = Color.FromArgb("#E7F5EE");
    public static readonly Color Warn = Color.FromArgb("#8A5A00");
    public static readonly Color WarnSoft = Color.FromArgb("#FFF4D6");
    public static readonly Color InputBg = Color.FromArgb("#FFFDF9");
    public static readonly Color CodeBg = Color.FromArgb("#F3F0E8");
    public static readonly Color Placeholder = Color.FromArgb("#A39E94");
    public static readonly Color Cool = Color.FromArgb("#3F5B78");
    public static readonly Color CoolSoft = Color.FromArgb("#E9EFF5");
    public static readonly Color Violet = Color.FromArgb("#6A5586");
    public static readonly Color VioletSoft = Color.FromArgb("#EFEAF5");
    public static readonly Color NeutralSoft = Color.FromArgb("#ECEAE3");
    public static readonly Color NeutralSoft2 = Color.FromArgb("#F1EFE8");
    public static readonly Color ProgressBg = Color.FromArgb("#E6E2D8");
    public static readonly Color ProgQueued = Color.FromArgb("#D9D3C7");
    public static readonly Color ProgRunning = Color.FromArgb("#E3B39F");
    public static readonly Color ProgFailed = Color.FromArgb("#E8B4AE");
    public static readonly Color ProgSucceeded = Color.FromArgb("#B7D8C2");
    public static readonly Color ProgCanceled = Color.FromArgb("#C9C1B4");

    public const string SerifFont = "Georgia";
    public const string MonoFont = "Consolas";

    // ------------------------------------------------------------ 文本

    public static Label Title(string text, double size = 26) => new()
    {
        Text = text, FontSize = size, FontFamily = SerifFont, FontAttributes = FontAttributes.Bold, TextColor = Ink, LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label H2(string text) => new()
    {
        Text = text, FontSize = 16.5, FontFamily = SerifFont, FontAttributes = FontAttributes.Bold, TextColor = Ink, LineBreakMode = LineBreakMode.WordWrap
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
        Text = text, FontSize = 12, FontFamily = MonoFont, TextColor = InkSoft, LineBreakMode = LineBreakMode.WordWrap
    };

    // ------------------------------------------------------------ 容器

    public static Border Card(View content, Thickness? padding = null) => new()
    {
        BackgroundColor = CardBg,
        Stroke = Line,
        StrokeThickness = 1,
        StrokeShape = new RoundRectangle { CornerRadius = 14 },
        Padding = padding ?? new Thickness(20),
        Content = content
    };

    public static Border SoftCard(View content, Color soft, Thickness? padding = null) => new()
    {
        BackgroundColor = soft,
        Stroke = Colors.Transparent,
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = 11 },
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
            CornerRadius = 10,
            FontSize = 13.5,
            FontAttributes = FontAttributes.Bold,
            Padding = new Thickness(18, 8),
            HeightRequest = 40,
            MinimumHeightRequest = 40,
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
        var b = BaseButton(text, AccentSoft, AccentDark, AccentLine);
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
        var b = BaseButton(text, DangerSoft, Danger, DangerLine);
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
        b.CornerRadius = 9;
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

    public static Editor Editor(string placeholder = "") => new()
    {
        Placeholder = placeholder,
        PlaceholderColor = Placeholder,
        FontSize = 14,
        TextColor = Ink,
        BackgroundColor = InputBg,
        AutoSize = EditorAutoSizeOption.Disabled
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
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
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

    public static void OpenUrl(string url)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(url))
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { /* 忽略外壳打开失败 */ }
    }
}
