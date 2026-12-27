using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace TarkovUpdateHelper;

internal sealed class TarkovProgressBar : Control
{
    private int _value;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int Minimum { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int Maximum { get; set; } = 1000;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int Value
    {
        get => _value;
        set { _value = Math.Clamp(value, Minimum, Maximum); Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var bg = new SolidBrush(Color.FromArgb(18, 21, 22))) g.FillRectangle(bg, rect);
        using (var border = new Pen(Color.FromArgb(95, 88, 60))) g.DrawRectangle(border, rect);
        var ratio = Maximum > Minimum ? (Value - Minimum) / (double)(Maximum - Minimum) : 0;
        var fillWidth = (int)Math.Round((Width - 4) * Math.Clamp(ratio, 0, 1));
        if (fillWidth > 0)
        {
            var fill = new Rectangle(2, 2, fillWidth, Height - 4);
            using var lg = new LinearGradientBrush(fill, Color.FromArgb(138, 116, 62), Color.FromArgb(238, 210, 140), 0f);
            g.FillRectangle(lg, fill);
        }
    }
}
