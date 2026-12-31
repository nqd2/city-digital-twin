using System;

namespace Project.Diagnostics.Editor.Video
{
    /// <summary>
    /// Compact 5x7 scaled-2x bitmap font renderer that burns frame-exact HUD strings directly into
    /// bottom-up Unity ReadPixels RGB24 buffers so FFmpeg -vf vflip displays zero-drift upright text.
    /// </summary>
    internal static class Rgb24BitmapHud
    {
        public static void DrawBanner(byte[] rgb24, int width, int height, string line1, string line2)
        {
            const int scale = 2;
            const int charAdvance = 6 * scale; // 12 px per character
            int maxChars = Math.Max(line1?.Length ?? 0, line2?.Length ?? 0);
            int boxW = Math.Min(width - 24, maxChars * charAdvance + 24);
            const int boxX = 12;
            const int boxY = 12;
            const int boxH = 48;

            // Alpha-blend dark slate background box (rgba 12, 16, 22, 0.76)
            for (int sy = boxY; sy < boxY + boxH && sy < height; sy++)
            {
                int bufY = (height - 1) - sy;
                int rowBase = bufY * width * 3;
                for (int sx = boxX; sx < boxX + boxW && sx < width; sx++)
                {
                    int idx = rowBase + sx * 3;
                    rgb24[idx + 0] = (byte)((rgb24[idx + 0] * 60 + 12 * 196) >> 8);
                    rgb24[idx + 1] = (byte)((rgb24[idx + 1] * 60 + 16 * 196) >> 8);
                    rgb24[idx + 2] = (byte)((rgb24[idx + 2] * 60 + 24 * 196) >> 8);
                }
            }

            DrawString(rgb24, width, height, boxX + 12, boxY + 8, line1 ?? string.Empty, scale, 245, 250, 255);
            DrawString(rgb24, width, height, boxX + 12, boxY + 28, line2 ?? string.Empty, scale, 188, 214, 242);
        }

        private static void DrawString(
            byte[] rgb24, int width, int height,
            int startX, int startY, string text, int scale,
            byte r, byte g, byte b)
        {
            int cx = startX;
            for (int i = 0; i < text.Length; i++)
            {
                ulong glyph = GetGlyph5x7(char.ToUpperInvariant(text[i]));
                if (glyph != 0UL)
                {
                    for (int gy = 0; gy < 7; gy++)
                    {
                        uint rowBits = (uint)((glyph >> ((6 - gy) * 5)) & 0x1FUL);
                        if (rowBits == 0u) continue;
                        for (int gx = 0; gx < 5; gx++)
                        {
                            if (((rowBits >> (4 - gx)) & 1u) == 0u) continue;
                            for (int dy = 0; dy < scale; dy++)
                            {
                                int sy = startY + gy * scale + dy;
                                if (sy < 0 || sy >= height) continue;
                                int bufY = (height - 1) - sy;
                                int rowBase = bufY * width * 3;
                                for (int dx = 0; dx < scale; dx++)
                                {
                                    int sx = cx + gx * scale + dx;
                                    if (sx < 0 || sx >= width) continue;
                                    int idx = rowBase + sx * 3;
                                    rgb24[idx + 0] = r;
                                    rgb24[idx + 1] = g;
                                    rgb24[idx + 2] = b;
                                }
                            }
                        }
                    }
                }
                cx += 6 * scale;
                if (cx + 5 * scale >= width) break;
            }
        }

        private static ulong Pack(int r0, int r1, int r2, int r3, int r4, int r5, int r6) =>
            ((ulong)(uint)r0 << 30) | ((ulong)(uint)r1 << 25) | ((ulong)(uint)r2 << 20) | ((ulong)(uint)r3 << 15) |
            ((ulong)(uint)r4 << 10) | ((ulong)(uint)r5 << 5) | (uint)r6;

        private static ulong GetGlyph5x7(char c)
        {
            switch (c)
            {
                case '0': return Pack(0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E);
                case '1': return Pack(0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E);
                case '2': return Pack(0x0E, 0x11, 0x01, 0x06, 0x08, 0x10, 0x1F);
                case '3': return Pack(0x1F, 0x02, 0x04, 0x06, 0x01, 0x11, 0x0E);
                case '4': return Pack(0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02);
                case '5': return Pack(0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E);
                case '6': return Pack(0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E);
                case '7': return Pack(0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08);
                case '8': return Pack(0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E);
                case '9': return Pack(0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C);
                case 'A': return Pack(0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11);
                case 'B': return Pack(0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E);
                case 'C': return Pack(0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E);
                case 'D': return Pack(0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C);
                case 'E': return Pack(0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F);
                case 'F': return Pack(0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10);
                case 'G': return Pack(0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F);
                case 'H': return Pack(0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11);
                case 'I': return Pack(0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E);
                case 'J': return Pack(0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C);
                case 'K': return Pack(0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11);
                case 'L': return Pack(0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F);
                case 'M': return Pack(0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11);
                case 'N': return Pack(0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11);
                case 'O': return Pack(0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E);
                case 'P': return Pack(0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10);
                case 'Q': return Pack(0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D);
                case 'R': return Pack(0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11);
                case 'S': return Pack(0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E);
                case 'T': return Pack(0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04);
                case 'U': return Pack(0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E);
                case 'V': return Pack(0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04);
                case 'W': return Pack(0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11);
                case 'X': return Pack(0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11);
                case 'Y': return Pack(0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04);
                case 'Z': return Pack(0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F);
                case '-': return Pack(0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00);
                case '|': return Pack(0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04);
                case '(': return Pack(0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02);
                case ')': return Pack(0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08);
                case ',': return Pack(0x00, 0x00, 0x00, 0x00, 0x06, 0x04, 0x08);
                case '.': return Pack(0x00, 0x00, 0x00, 0x00, 0x00, 0x06, 0x06);
                case ':': return Pack(0x00, 0x06, 0x06, 0x00, 0x06, 0x06, 0x00);
                default: return 0UL;
            }
        }
    }
}
