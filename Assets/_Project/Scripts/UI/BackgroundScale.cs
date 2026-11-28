using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// Replaces the deprecated <c>style.unityBackgroundScaleMode</c>: Unity 6 splits a background's scale mode into
    /// background-position / -repeat / -size, and <see cref="BackgroundPropertyHelper"/> converts a ScaleMode into them.
    /// </summary>
    internal static class BackgroundScale
    {
        public static void Set(IStyle style, ScaleMode mode)
        {
            var position = BackgroundPropertyHelper.ConvertScaleModeToBackgroundPosition(mode);
            style.backgroundPositionX = position;
            style.backgroundPositionY = position;
            style.backgroundRepeat = BackgroundPropertyHelper.ConvertScaleModeToBackgroundRepeat(mode);
            style.backgroundSize = BackgroundPropertyHelper.ConvertScaleModeToBackgroundSize(mode);
        }
    }
}
