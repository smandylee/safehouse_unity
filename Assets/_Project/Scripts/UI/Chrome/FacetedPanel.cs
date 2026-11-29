using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI.Chrome
{
    /// <summary>
    /// A panel with its top-left and bottom-right corners cut off, a one-pixel top highlight and
    /// bottom shadow standing in for a bevel, and small accent brackets on the two corners left
    /// square. USS has no clip-path and no gradients, so this draws its own background with
    /// Painter2D instead of relying on background-color/border-width - those stay unset on this
    /// element's USS so nothing double-draws underneath.
    /// </summary>
    [UxmlElement]
    public partial class FacetedPanel : VisualElement
    {
        // Tarkov-style window by default: square corners, a lighter title strip, no corner brackets. The cut
        // corners and brackets of the first artboard are still available through these attributes.
        [UxmlAttribute] public float CutSize { get; set; } = 0f;
        [UxmlAttribute] public float BracketSize { get; set; } = 18f;
        [UxmlAttribute] public Color FillColor { get; set; } = new Color(0.078f, 0.078f, 0.071f, 0.94f);
        [UxmlAttribute] public Color BorderColor { get; set; } = new Color(0.208f, 0.204f, 0.184f);
        [UxmlAttribute] public Color TopHighlight { get; set; } = new Color(1f, 1f, 1f, 0.06f);
        [UxmlAttribute] public Color BottomShadow { get; set; } = new Color(0f, 0f, 0f, 0.5f);
        [UxmlAttribute] public Color AccentColor { get; set; } = new Color(0.753f, 0.698f, 0.518f);
        [UxmlAttribute] public bool ShowBrackets { get; set; } = false;

        /// <summary>Height of the title strip across the top (the panel's header row sits in it); 0 for none.</summary>
        [UxmlAttribute] public float HeaderHeight { get; set; } = 44f;

        [UxmlAttribute] public Color HeaderColor { get; set; } = new Color(0.125f, 0.122f, 0.110f, 0.96f);

        public FacetedPanel()
        {
            generateVisualContent += OnGenerateVisualContent;
        }

        /// <summary>
        /// The box the frame is drawn around, in this element's own coordinates: its whole size,
        /// padding included - NOT <see cref="VisualElement.contentRect"/>, which is what is left
        /// over after padding. Drawing to contentRect put the frame at the element's top-left but
        /// sized it two paddings too small, so children - which sit inside the padding - hung out
        /// past its right and bottom edges while the left and top still looked correctly inset.
        /// Exposed so a test can pin that down; see FacetedPanelTests.
        /// </summary>
        public Rect FrameRect => new Rect(0, 0, layout.width, layout.height);

        private void OnGenerateVisualContent(MeshGenerationContext mgc)
        {
            var w = FrameRect.width;
            var h = FrameRect.height;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            // Clamp so a panel narrower/shorter than twice the cut never produces a bowtie shape.
            var cut = Mathf.Min(CutSize, w / 2f, h / 2f);

            var painter = mgc.painter2D;

            // The cut-corner hexagon: square at top-right and bottom-left, cut at top-left and
            // bottom-right - matches the artboard's clip-path polygon exactly.
            painter.BeginPath();
            painter.MoveTo(new Vector2(cut, 0));
            painter.LineTo(new Vector2(w, 0));
            painter.LineTo(new Vector2(w, h - cut));
            painter.LineTo(new Vector2(w - cut, h));
            painter.LineTo(new Vector2(0, h));
            painter.LineTo(new Vector2(0, cut));
            painter.ClosePath();
            painter.fillColor = FillColor;
            painter.Fill();

            // The title strip: a lighter band across the top with a hairline under it, like a Tarkov window header.
            var header = Mathf.Min(HeaderHeight, h);
            if (header > 0f)
            {
                painter.BeginPath();
                painter.MoveTo(new Vector2(cut, 0));
                painter.LineTo(new Vector2(w, 0));
                painter.LineTo(new Vector2(w, header));
                painter.LineTo(new Vector2(0, header));
                painter.LineTo(new Vector2(0, Mathf.Min(cut, header)));
                painter.ClosePath();
                painter.fillColor = HeaderColor;
                painter.Fill();

                painter.BeginPath();
                painter.MoveTo(new Vector2(0, header - 0.5f));
                painter.LineTo(new Vector2(w, header - 0.5f));
                painter.strokeColor = new Color(0f, 0f, 0f, 0.55f);
                painter.lineWidth = 1f;
                painter.Stroke();
            }

            painter.BeginPath();
            painter.MoveTo(new Vector2(cut, 0));
            painter.LineTo(new Vector2(w, 0));
            painter.LineTo(new Vector2(w, h - cut));
            painter.LineTo(new Vector2(w - cut, h));
            painter.LineTo(new Vector2(0, h));
            painter.LineTo(new Vector2(0, cut));
            painter.ClosePath();
            painter.strokeColor = BorderColor;
            painter.lineWidth = 1f;
            painter.Stroke();

            // Bevel: a light line along the top edge, a dark one along the bottom edge, inset by
            // half a pixel so they sit inside the border stroke rather than on top of it.
            painter.BeginPath();
            painter.MoveTo(new Vector2(cut, 0.5f));
            painter.LineTo(new Vector2(w, 0.5f));
            painter.strokeColor = TopHighlight;
            painter.lineWidth = 1f;
            painter.Stroke();

            painter.BeginPath();
            painter.MoveTo(new Vector2(w - cut, h - 0.5f));
            painter.LineTo(new Vector2(0, h - 0.5f));
            painter.strokeColor = BottomShadow;
            painter.lineWidth = 1f;
            painter.Stroke();

            if (!ShowBrackets)
            {
                return;
            }

            var bracket = Mathf.Min(BracketSize, w, h);
            painter.strokeColor = AccentColor;
            painter.lineWidth = 2f;

            // Top-right corner: one arm along the top edge, one along the right edge.
            painter.BeginPath();
            painter.MoveTo(new Vector2(w - bracket, 1f));
            painter.LineTo(new Vector2(w - 1f, 1f));
            painter.LineTo(new Vector2(w - 1f, bracket));
            painter.Stroke();

            // Bottom-left corner: the same shape, rotated to the opposite square corner.
            painter.BeginPath();
            painter.MoveTo(new Vector2(bracket, h - 1f));
            painter.LineTo(new Vector2(1f, h - 1f));
            painter.LineTo(new Vector2(1f, h - bracket));
            painter.Stroke();
        }
    }
}
