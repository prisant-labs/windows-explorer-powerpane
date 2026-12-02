using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PowerPane.UI
{
    /// <summary>Draws the small labels that say what a file drop from Explorer will do (#329). They
    /// are drawn on adorners, never added as elements, so no row moves or changes height under the
    /// pointer while a drag measures where it is.</summary>
    internal static class DropHintDrawing
    {
        private const double FontSize = 11;
        private const double PadX = 6;
        private const double PadY = 2;
        private const double Radius = 3;

        /// <summary>Draws <paramref name="text"/> in a filled pill whose right edge is at
        /// <paramref name="right"/> and whose middle is at <paramref name="centerY"/>, trimmed with an
        /// ellipsis to <paramref name="maxWidth"/>.</summary>
        internal static void Label(DrawingContext dc, Visual owner, string text, double right, double centerY,
            double maxWidth, Brush fill, Brush foreground)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= PadX * 2 + 8) return;
            double dip = 1.0;
            try { dip = VisualTreeHelper.GetDpi(owner).PixelsPerDip; } catch (InvalidOperationException) { }
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                FontSize, foreground, dip)
            {
                MaxTextWidth = maxWidth - PadX * 2,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            double w = Math.Min(ft.WidthIncludingTrailingWhitespace, maxWidth - PadX * 2) + PadX * 2;
            double h = ft.Height + PadY * 2;
            var box = new Rect(right - w, centerY - h / 2, w, h);
            dc.DrawRoundedRectangle(fill, null, box, Radius, Radius);
            dc.DrawText(ft, new Point(box.X + PadX, box.Y + PadY));
        }

        /// <summary>The widest a label may be inside an element of <paramref name="width"/>: most of
        /// it, so the start of the row's own name stays readable beside the label.</summary>
        internal static double MaxLabelWidth(double width)
        {
            return Math.Max(0, width * 0.7);
        }
    }

    /// <summary>The amber hint on a folder row that will take a drop, which changes files on disk
    /// (#329): a tinted fill, an edge, and a label that says what will happen.</summary>
    internal sealed class DropRowAdorner : Adorner
    {
        private readonly string _label;

        public DropRowAdorner(UIElement row, string label) : base(row)
        {
            _label = label;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = ((FrameworkElement)AdornedElement).RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            var edge = new Pen(UiHelpers.AppBrush("DropIntoBorder"), 1);
            dc.DrawRoundedRectangle(UiHelpers.AppBrush("DropIntoBackground"), edge,
                new Rect(0.5, 0.5, Math.Max(0, size.Width - 1), Math.Max(0, size.Height - 1)), 4, 4);
            DropHintDrawing.Label(dc, this, _label, size.Width - 4, size.Height / 2,
                DropHintDrawing.MaxLabelWidth(size.Width),
                UiHelpers.AppBrush("DropIntoLabelBackground"), UiHelpers.AppBrush("DropIntoLabelText"));
        }
    }

    /// <summary>The blue outline around a whole group that a drop will add a pin to (#329), with an
    /// "Add to" label at its top right.</summary>
    internal sealed class DropOutlineAdorner : Adorner
    {
        private string _label;
        private bool _visible;

        public DropOutlineAdorner(UIElement block) : base(block)
        {
            IsHitTestVisible = false;
        }

        public void Show(string label)
        {
            if (_visible && string.Equals(_label, label, StringComparison.Ordinal)) return;
            _label = label;
            _visible = true;
            InvalidateVisual();
        }

        public void Hide()
        {
            if (!_visible) return;
            _visible = false;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_visible) return;
            var size = ((FrameworkElement)AdornedElement).RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            var accent = UiHelpers.AppBrush("AccentBrush");
            dc.DrawRoundedRectangle(null, new Pen(accent, 2),
                new Rect(2, 1, Math.Max(0, size.Width - 4), Math.Max(0, size.Height - 2)), 4, 4);
            DropHintDrawing.Label(dc, this, _label, size.Width - 6, 13,
                DropHintDrawing.MaxLabelWidth(size.Width), accent, UiHelpers.AppBrush("TextOnAccent"));
        }
    }
}
