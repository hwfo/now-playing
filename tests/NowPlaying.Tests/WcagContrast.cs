using System;
using System.Drawing;

namespace NowPlaying.Tests
{
    // WCAG 2.x relative luminance / contrast ratio for the theme colour assertions. Alpha is
    // ignored, so tests also check that text colours are opaque before relying on the ratio.
    internal static class WcagContrast
    {
        public static double Luminance(Color color)
        {
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }

        public static double Ratio(Color first, Color second)
        {
            double a = Luminance(first);
            double b = Luminance(second);
            double lighter = Math.Max(a, b);
            double darker = Math.Min(a, b);
            return (lighter + 0.05) / (darker + 0.05);
        }

        private static double Channel(int value)
        {
            double channel = value / 255.0;
            return channel <= 0.03928
                ? channel / 12.92
                : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
    }
}
