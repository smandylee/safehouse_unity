using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI.Chrome
{
    /// <summary>
    /// The screen backdrop: a warm near-black with film grain, a soft vignette and faint horizontal scan lines,
    /// the way Tarkov's menus sit on a dark, slightly dirty field rather than flat colour. Generated once in code
    /// (no texture asset to ship) and shared by every screen.
    /// </summary>
    public static class Backdrop
    {
        private const int Width = 720;
        private const int Height = 450;
        private static Texture2D _texture;

        /// <summary>Puts the backdrop behind every <c>.gear-root</c> under <paramref name="root"/>.</summary>
        public static void Apply(VisualElement root)
        {
            if (root == null)
            {
                return;
            }

            var texture = Texture;
            root.Query(className: "gear-root").ForEach(element =>
            {
                element.style.backgroundImage = new StyleBackground(texture);
                BackgroundScale.Set(element.style, ScaleMode.StretchToFill);
            });
        }

        private static Texture2D Texture => _texture != null ? _texture : (_texture = Build());

        private static Texture2D Build()
        {
            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
            {
                name = "Safehouse Backdrop",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };

            var pixels = new Color32[Width * Height];
            var random = new System.Random(1979);
            var center = new Vector2(Width * 0.5f, Height * 0.42f);
            var reach = new Vector2(Width * 0.75f, Height * 0.85f);
            for (var y = 0; y < Height; y++)
            {
                var scan = y % 3 == 0 ? -1.5f : 0f;
                for (var x = 0; x < Width; x++)
                {
                    var dx = (x - center.x) / reach.x;
                    var dy = (y - center.y) / reach.y;
                    var vignette = Mathf.Clamp01(1f - (dx * dx + dy * dy));
                    var grain = (float)(random.NextDouble() - 0.5) * 7f;
                    var light = 9f + vignette * 9f + grain + scan;
                    var r = (byte)Mathf.Clamp(light + 1.5f, 0, 255);
                    var g = (byte)Mathf.Clamp(light + 1f, 0, 255);
                    var b = (byte)Mathf.Clamp(light - 0.5f, 0, 255);
                    pixels[y * Width + x] = new Color32(r, g, b, 255);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
