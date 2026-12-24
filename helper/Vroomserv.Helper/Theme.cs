using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Vroomserv.Helper;

/// <summary>The colours of the web app.</summary>
internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(0x04, 0x13, 0x0e);
    public static readonly Color Panel = Color.FromArgb(0x0a, 0x22, 0x19);
    public static readonly Color Line = Color.FromArgb(0x1b, 0x3d, 0x30);
    public static readonly Color Cream = Color.FromArgb(0xef, 0xe6, 0xd0);
    public static readonly Color Tan = Color.FromArgb(0xc8, 0xb3, 0x80);
    public static readonly Color Green = Color.FromArgb(0x2f, 0x94, 0x60);
    public static readonly Color Text = Color.FromArgb(0xe4, 0xeb, 0xe5);
    public static readonly Color Muted = Color.FromArgb(0x8f, 0xa8, 0x9b);

    public static Font Font(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);

    public static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(100, 34),
            Padding = new Padding(10, 2, 10, 2),
            FlatStyle = FlatStyle.Flat,
            Font = Font(9.75f, FontStyle.Bold),
            BackColor = primary ? Cream : Line,
            ForeColor = primary ? Background : Cream,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.White : Green;
        return button;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void DarkTitleBar(IntPtr window)
    {
        var on = 1;
        _ = DwmSetWindowAttribute(window, 20, ref on, sizeof(int)); // ignored on old Windows
    }
}

/// <summary>Icon, name and two slanted stripes.</summary>
internal sealed class Header : Control
{
    private readonly Image _logo;

    public Header()
    {
        using var stream = typeof(Header).Assembly.GetManifestResourceStream("app.ico")!;
        using var icon = new Icon(stream, 256, 256);
        _logo = icon.ToBitmap();
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 84;
        BackColor = Theme.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var scale = DeviceDpi / 96f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(_logo, 16 * scale, 14 * scale, 56 * scale, 56 * scale);

        using var title = Theme.Font(17, FontStyle.Bold | FontStyle.Italic);
                TextRenderer.DrawText(g, "Vroom Helper", title, new Point((int)(86 * scale), (int)(25 * scale)), Theme.Cream);

        Stripe(Theme.Green, 76, 22);
        Stripe(Theme.Tan, 46, 12);

        void Stripe(Color colour, float fromRight, float width)
        {
            float x = Width - fromRight * scale, w = width * scale, slant = 36 * scale;
            using var brush = new SolidBrush(colour);
            g.FillPolygon(brush, [new PointF(x, 0), new PointF(x + w, 0), new PointF(x + w - slant, Height), new PointF(x - slant, Height)]);
        }
    }
}

/// <summary>The running transfers, each with its progress.</summary>
internal sealed class TransferList : Control
{
    private const int RowHeight = 46;
    private IReadOnlyList<(string Title, long Sent, long Total)> _rows = [];

    public TransferList()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 24;
    }

    public void Show(IReadOnlyList<(string Title, long Sent, long Total)> rows)
    {
        var height = LogicalToDeviceUnits(Math.Max(24, rows.Count * RowHeight));
        if (Height != height) Height = height;
        if (rows.SequenceEqual(_rows)) return;
        _rows = rows;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, "Nothing is being sent.", Font, Point.Empty, Theme.Muted);
            return;
        }
        var y = 0;
        foreach (var (title, sent, total) in _rows)
        {
            var part = total > 0 ? Math.Min(1.0, (double)sent / total) : 0;
            var amount = total > 0 ? $"{Amount(sent)} of {Amount(total)}" : "Starting";
            var amountWidth = TextRenderer.MeasureText(g, amount, Font).Width;
            var textHeight = LogicalToDeviceUnits(22);
            TextRenderer.DrawText(g, title, Font, new Rectangle(0, y, Width - amountWidth - 8, textHeight), Theme.Text,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, amount, Font, new Point(Width - amountWidth, y), Theme.Muted);

            var bar = new Rectangle(0, y + LogicalToDeviceUnits(26), Width, LogicalToDeviceUnits(8));
            using var back = new SolidBrush(Theme.Line);
            using var front = new SolidBrush(Theme.Green);
            g.FillRectangle(back, bar);
            g.FillRectangle(front, bar with { Width = (int)(bar.Width * part) });
            y += LogicalToDeviceUnits(RowHeight);
        }
    }

    private static string Amount(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB"
        : bytes >= 1_000_000 ? $"{bytes / 1e6:0} MB" : $"{Math.Max(1, bytes / 1000)} KB";
}
