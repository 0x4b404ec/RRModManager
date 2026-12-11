using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RRModManager.App;

/// <summary>
/// 启动页完全自绘：深底光晕、小怪兽浮动/眨眼/眼睛跟随鼠标、矢量字标和圆角滑片进度。
/// 用单个控件绘制，淡出时整层一起降透明度，不会出现控件残留。
/// </summary>
internal sealed class SplashScreen : Control
{
    private const string WordmarkResource = "RRModManager.App.Assets.splash-wordmark.png";
    private const string WordmarkDarkResource = "RRModManager.App.Assets.splash-wordmark-dark.png";

    private readonly string version;
    private readonly bool dark;
    private readonly Image? wordmark;
    private readonly System.Windows.Forms.Timer timer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Font subtitleFont = new("Segoe UI", 10.5f);
    private readonly Font stepFont = new("Segoe UI", 9.5f);
    private readonly Font versionFont = new("Segoe UI", 8.5f);
    private readonly Font fallbackTitleFont = new("Segoe UI", 25f, FontStyle.Bold);
    private readonly Button retryButton;
    private readonly Button exitButton;

    private string step = "准备运行环境";
    private string? error;
    private Action? retryAction;
    private Action? exitAction;
    private float opacity = 1f;
    private bool fading;

    private Color BackgroundColor => dark
        ? Color.FromArgb(17, 17, 19)
        : Color.FromArgb(246, 243, 241);
    private Color MutedColor => dark
        ? Color.FromArgb(160, 160, 170)
        : Color.FromArgb(96, 96, 108);
    private Color TextColor => dark
        ? Color.FromArgb(235, 235, 240)
        : Color.FromArgb(32, 32, 40);
    private Color VersionColor => dark
        ? Color.FromArgb(105, 105, 118)
        : Color.FromArgb(125, 125, 138);

    public SplashScreen(string version, bool dark)
    {
        this.version = version;
        this.dark = dark;
        Dock = DockStyle.Fill;
        BackColor = BackgroundColor;
        DoubleBuffered = true;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint |
            ControlStyles.ResizeRedraw,
            true);

        wordmark = LoadWordmark(dark);
        retryButton = CreateErrorButton("重试", Color.FromArgb(211, 59, 59));
        exitButton = CreateErrorButton("退出", Color.FromArgb(42, 42, 48));
        retryButton.Visible = false;
        exitButton.Visible = false;
        retryButton.Click += (_, _) => retryAction?.Invoke();
        exitButton.Click += (_, _) => exitAction?.Invoke();
        Controls.Add(retryButton);
        Controls.Add(exitButton);

        timer = new System.Windows.Forms.Timer { Interval = 33 };
        timer.Tick += (_, _) =>
        {
            if (Visible && !fading)
            {
                Invalidate();
            }
        };
        timer.Start();
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                timer.Start();
            }
            else
            {
                timer.Stop();
            }
        };
    }

    public void SetStep(string value)
    {
        step = value;
        Invalidate();
    }

    public void ShowError(string message, Action retry, Action exit)
    {
        error = message;
        retryAction = retry;
        exitAction = exit;
        retryButton.Visible = true;
        exitButton.Visible = true;
        LayoutErrorButtons();
        Invalidate();
    }

    public async Task FadeOutAsync()
    {
        if (fading)
        {
            return;
        }

        fading = true;
        for (var frame = 1; frame <= 12; frame++)
        {
            opacity = 1f - frame / 12f;
            Invalidate();
            await Task.Delay(15);
        }

        Visible = false;
        fading = false;
        opacity = 1f;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutErrorButtons();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var target = e.Graphics;
        Bitmap? snapshot = null;

        if (opacity < 1f)
        {
            snapshot = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppArgb);
            target = Graphics.FromImage(snapshot);
            target.SmoothingMode = SmoothingMode.AntiAlias;
        }

        try
        {
            DrawContent(target);
        }
        finally
        {
            if (snapshot is not null)
            {
                target.Dispose();
                using var attributes = new ImageAttributes();
                var matrix = new ColorMatrix { Matrix33 = opacity };
                attributes.SetColorMatrix(matrix);
                e.Graphics.DrawImage(
                    snapshot,
                    new Rectangle(0, 0, Width, Height),
                    0,
                    0,
                    snapshot.Width,
                    snapshot.Height,
                    GraphicsUnit.Pixel,
                    attributes);
                snapshot.Dispose();
            }
        }
    }

    private void DrawContent(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(BackgroundColor);

        var scale = Math.Max(0.75f, Math.Min(Width / 1100f, Height / 700f));
        var centerX = Width / 2f;
        var centerY = Height * 0.40f;
        var seconds = (float)clock.Elapsed.TotalSeconds;

        DrawGlow(g, centerX, centerY + 10 * scale, 280 * scale);
        DrawMonster(g, centerX, centerY, scale, seconds);

        var wordmarkWidth = Math.Min(560 * scale, Width * 0.58f);
        var wordmarkHeight = wordmark is null
            ? 42 * scale
            : wordmarkWidth * wordmark.Height / wordmark.Width;
        var wordmarkTop = centerY + 118 * scale;
        if (wordmark is not null)
        {
            g.DrawImage(
                wordmark,
                new RectangleF(
                    centerX - wordmarkWidth / 2,
                    wordmarkTop,
                    wordmarkWidth,
                    wordmarkHeight));
        }
        else
        {
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            g.DrawString(
                "RR MOD MANAGER",
                fallbackTitleFont,
                new SolidBrush(TextColor),
                new RectangleF(0, wordmarkTop, Width, wordmarkHeight),
                format);
        }

        var muted = new SolidBrush(MutedColor);
        try
        {
            DrawCentered(g, "RE Engine mod manager —— rrmm", subtitleFont, muted,
                centerX, wordmarkTop + wordmarkHeight + 14 * scale);
        }
        finally
        {
            muted.Dispose();
        }

        if (error is not null)
        {
            DrawError(g, scale);
            return;
        }

        var stepBrush = new SolidBrush(TextColor);
        try
        {
            DrawCentered(g, step, stepFont, stepBrush,
                centerX, wordmarkTop + wordmarkHeight + 44 * scale);
        }
        finally
        {
            stepBrush.Dispose();
        }

        DrawProgress(g, centerX, wordmarkTop + wordmarkHeight + 74 * scale, scale, seconds);

        var versionBrush = new SolidBrush(VersionColor);
        try
        {
            DrawCentered(g, $"v{version}", versionFont, versionBrush,
                centerX, Height - 34 * scale);
        }
        finally
        {
            versionBrush.Dispose();
        }
    }

    private void DrawGlow(Graphics g, float centerX, float centerY, float radius)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(centerX - radius, centerY - radius * 0.72f, radius * 2, radius * 1.44f);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = dark
                ? Color.FromArgb(44, 211, 59, 59)
                : Color.FromArgb(30, 211, 59, 59),
            SurroundColors = [Color.FromArgb(0, 211, 59, 59)],
        };
        g.FillPath(brush, path);
    }

    private void DrawMonster(Graphics g, float centerX, float centerY, float scale, float seconds)
    {
        var bounce = (float)Math.Sin(seconds * 3.4) * 9 * scale;
        var top = centerY - 62 * scale + bounce;
        var bottom = centerY + 110 * scale + bounce;
        var half = 82 * scale;

        var bodyWidth = (int)Math.Ceiling(half * 2) + 2;
        var bodyHeight = (int)Math.Ceiling(bottom - top) + 2;
        if (bodyWidth > 1 && bodyHeight > 1)
        {
            using var bodyBitmap = new Bitmap(bodyWidth, bodyHeight, PixelFormat.Format32bppArgb);
            using (var bodyGraphics = Graphics.FromImage(bodyBitmap))
            {
                bodyGraphics.SmoothingMode = SmoothingMode.AntiAlias;
                var localCenter = bodyWidth / 2f;
                var localTop = 1f;
                var localBottom = bodyHeight + 24f;

                using var body = new GraphicsPath();
                body.StartFigure();
                body.AddBezier(
                    localCenter - half, localBottom,
                    localCenter - half, localTop + 42 * scale,
                    localCenter - half * 0.55f, localTop,
                    localCenter, localTop);
                body.AddBezier(
                    localCenter, localTop,
                    localCenter + half * 0.55f, localTop,
                    localCenter + half, localTop + 42 * scale,
                    localCenter + half, localBottom);
                body.AddLine(localCenter + half, localBottom, localCenter - half, localBottom);
                body.CloseFigure();

                using var bodyBrush = new SolidBrush(Color.FromArgb(26, 26, 29));
                bodyGraphics.FillPath(bodyBrush, body);
            }

            ApplyBodyFade(bodyBitmap, 0.58f);
            g.DrawImage(bodyBitmap, centerX - half, top - 1);
        }

        var eyeY = centerY + 10 * scale + bounce;
        var eyeDx = 26 * scale;
        var eyeRadius = 18 * scale;
        var blinkPhase = seconds % 3.4f;
        var eyeScaleY = blinkPhase > 3.26f ? 0.12f : 1f;

        var cursor = PointToClient(Cursor.Position);
        using var eyeBrush = new SolidBrush(Color.FromArgb(244, 241, 234));
        using var pupilBrush = new SolidBrush(Color.FromArgb(59, 37, 40));

        foreach (var eyeX in new[] { centerX - eyeDx, centerX + eyeDx })
        {
            g.FillEllipse(
                eyeBrush,
                eyeX - eyeRadius,
                eyeY - eyeRadius * eyeScaleY,
                eyeRadius * 2,
                eyeRadius * 2 * eyeScaleY);

            if (eyeScaleY < 0.5f)
            {
                continue;
            }

            var dx = cursor.X - eyeX;
            var dy = cursor.Y - eyeY;
            var length = Math.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
            var maxOffset = eyeRadius * 0.30f;
            var offset = Math.Min(maxOffset, length * 0.16f);
            var pupilRadius = eyeRadius * 0.42f;
            g.FillEllipse(
                pupilBrush,
                eyeX + dx / length * offset - pupilRadius,
                eyeY + dy / length * offset - pupilRadius,
                pupilRadius * 2,
                pupilRadius * 2);
        }
    }

    private static void ApplyBodyFade(Bitmap bitmap, float startRatio)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var length = Math.Abs(stride) * bitmap.Height;
            var bytes = new byte[length];
            Marshal.Copy(data.Scan0, bytes, 0, length);

            var start = Math.Clamp((int)(bitmap.Height * startRatio), 0, bitmap.Height - 1);
            var span = Math.Max(1, bitmap.Height - 1 - start);
            for (var y = start; y < bitmap.Height; y++)
            {
                var fade = 1f - (y - start) / (float)span;
                if (fade >= 1f)
                {
                    continue;
                }

                var row = y * stride;
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var index = row + x * 4 + 3;
                    bytes[index] = (byte)(bytes[index] * fade);
                }
            }

            Marshal.Copy(bytes, 0, data.Scan0, length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private void DrawProgress(Graphics g, float centerX, float top, float scale, float seconds)
    {
        var width = 260 * scale;
        var height = Math.Max(4, 5 * scale);
        var left = centerX - width / 2;

        using var track = RoundedRect(left, top, width, height, height / 2);
        using var trackBrush = new SolidBrush(dark
            ? Color.FromArgb(42, 42, 49)
            : Color.FromArgb(225, 222, 220));
        g.FillPath(trackBrush, track);

        var segmentWidth = width * 0.30f;
        var phase = (MathF.Sin(seconds * 1.8f) + 1f) / 2f;
        var segmentLeft = left + (width - segmentWidth) * phase;
        using var segment = RoundedRect(segmentLeft, top, segmentWidth, height, height / 2);
        using var segmentBrush = new SolidBrush(Color.FromArgb(211, 59, 59));
        g.FillPath(segmentBrush, segment);
    }

    private void DrawError(Graphics g, float scale)
    {
        var width = Math.Min(580 * scale, Width - 80f);
        var left = (Width - width) / 2;
        var top = Height * 0.62f;
        var boxHeight = 136 * scale;

        using var box = RoundedRect(left, top, width, boxHeight, 10 * scale);
        using var boxBrush = new SolidBrush(Color.FromArgb(44, 20, 24));
        using var border = new Pen(Color.FromArgb(211, 59, 59), 1);
        g.FillPath(boxBrush, box);
        g.DrawPath(border, box);

        using var titleFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        using var bodyFont = new Font("Segoe UI", 9f);
        using var format = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString("启动失败", titleFont, Brushes.WhiteSmoke,
            new RectangleF(left, top + 16 * scale, width, 24 * scale), format);
        using var errorBrush = new SolidBrush(Color.FromArgb(230, 230, 235));
        g.DrawString(error, bodyFont, errorBrush,
            new RectangleF(left + 20 * scale, top + 46 * scale, width - 40 * scale, 74 * scale));
    }

    private void LayoutErrorButtons()
    {
        if (!retryButton.Visible)
        {
            return;
        }

        var scale = Math.Max(0.75f, Math.Min(Width / 1100f, Height / 700f));
        var y = (int)(Height * 0.62f + 136 * scale + 14);
        var total = retryButton.Width + exitButton.Width + 12;
        var x = (Width - total) / 2;
        retryButton.Location = new Point(x, y);
        exitButton.Location = new Point(x + retryButton.Width + 12, y);
    }

    private void DrawCentered(Graphics g, string text, Font font, Brush brush, float centerX, float y)
    {
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Near,
        };
        g.DrawString(text, font, brush, new RectangleF(0, y, Width, font.Height + 8), format);
    }

    private static GraphicsPath RoundedRect(float x, float y, float width, float height, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(x, y, diameter, diameter, 180, 90);
        path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
        path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Button CreateErrorButton(string text, Color background)
    {
        var button = new Button
        {
            Text = text,
            Size = new Size(88, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = background,
            ForeColor = Color.WhiteSmoke,
            Font = new Font("Segoe UI", 9f),
            Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    private Image? LoadWordmark(bool useDark)
    {
        using var stream = typeof(SplashScreen).Assembly.GetManifestResourceStream(
            useDark ? WordmarkResource : WordmarkDarkResource);
        if (stream is null)
        {
            return null;
        }

        using var source = Image.FromStream(stream);
        return new Bitmap(source);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            wordmark?.Dispose();
            subtitleFont.Dispose();
            stepFont.Dispose();
            versionFont.Dispose();
            fallbackTitleFont.Dispose();
            retryButton.Dispose();
            exitButton.Dispose();
        }

        base.Dispose(disposing);
    }
}
