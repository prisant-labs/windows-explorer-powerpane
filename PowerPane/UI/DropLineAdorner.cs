using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PowerPane.UI
{
    /// <summary>A thin horizontal line drawn over a panel to show where a dragged item will drop.
    /// A file drag from Explorer also gets a label at the line's right end, which says the drop adds a
    /// pin (#329); drags inside the pane pass no label and look as they always have.</summary>
    internal sealed class DropLineAdorner : Adorner
    {
        private double _y;
        private bool _visible;
        private string _label;
        private readonly Pen _pen;

        public DropLineAdorner(UIElement adorned) : base(adorned)
        {
            IsHitTestVisible = false;
            var color = (Application.Current != null
                ? Application.Current.TryFindResource("AccentBrush") as SolidColorBrush
                : null) ?? new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));
            _pen = new Pen(new SolidColorBrush(color.Color), 2);
            _pen.Freeze();
        }

        public void Update(double y, string label = null)
        {
            // DragOver arrives many times a second with the pointer still; redraw only on a change.
            if (_visible && _y == y && string.Equals(_label, label, System.StringComparison.Ordinal)) return;
            _y = y;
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
            double w = ((FrameworkElement)AdornedElement).ActualWidth;
            dc.DrawLine(_pen, new Point(6, _y), new Point(w - 6, _y));
            if (_label != null)
                DropHintDrawing.Label(dc, this, _label, w - 6, _y, DropHintDrawing.MaxLabelWidth(w),
                    UiHelpers.AppBrush("AccentBrush"), UiHelpers.AppBrush("TextOnAccent"));
        }
    }
}
