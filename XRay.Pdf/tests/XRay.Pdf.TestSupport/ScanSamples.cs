namespace XRay.Pdf.TestSupport;

/// <summary>
/// Synthetic scanned pages for the mixed raster content tests and benchmark: lines of dark "words" made of 3-pixel
/// strokes on a tinted, gently shaded, noisy background, as a 150 dpi office scan of a colored form looks. The text bitmap is known,
/// so a test can measure the mask against it. Deterministic: the noise comes from a fixed linear congruential generator.
/// </summary>
public static class ScanSamples
{
    /// <summary>The 8-bit Gray or RGB samples of a scan, top row first, and its text bitmap (<see langword="true"/> = text).</summary>
    /// <param name="width">Pixels per row.</param>
    /// <param name="height">Rows.</param>
    /// <param name="components">1 (Gray) or 3 (RGB).</param>
    /// <param name="noise">The amplitude of the background noise, in sample values either way.</param>
    /// <returns>The samples and the text bitmap.</returns>
    public static (byte[] Samples, bool[] Text) Scan(int width, int height, int components, int noise = 3)
    {
        bool[] text = TextBitmap(width, height);
        byte[] samples = new byte[width * height * components];
        uint state = 12345;
        int[] ink = components == 1 ? [45] : [28, 40, 92];
        int[] paper = components == 1 ? [236] : [244, 236, 212];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                // A cream tint that darkens slightly toward the bottom right, as a scanner's uneven lighting does.
                int shade = ((x * 12) / width) + ((y * 12) / height);
                state = (state * 1664525) + 1013904223;
                int jitter = noise == 0 ? 0 : ((int)(state >> 24) % ((2 * noise) + 1)) - noise;
                bool isText = text[(y * width) + x];
                for (int c = 0; c < components; c++)
                {
                    int value = (isText ? ink[c] : paper[c] - shade) + jitter;
                    samples[(((y * width) + x) * components) + c] = (byte)Math.Clamp(value, 0, 255);
                }
            }
        }

        return (samples, text);
    }

    /// <summary>The text bitmap alone: lines of words, each word letters 12 pixels high of 3-pixel vertical and horizontal strokes.</summary>
    /// <param name="width">Pixels per row.</param>
    /// <param name="height">Rows.</param>
    /// <returns>One flag per pixel, row by row.</returns>
    public static bool[] TextBitmap(int width, int height)
    {
        bool[] text = new bool[width * height];
        uint state = 977;
        for (int top = 16; top + 12 < height - 12; top += 24)
        {
            int x = 16;
            while (x + 40 < width - 16)
            {
                state = (state * 1103515245) + 12345;
                int letters = 2 + (int)((state >> 16) % 6);
                for (int letter = 0; letter < letters && x + 9 < width - 16; letter++)
                {
                    state = (state * 1103515245) + 12345;
                    int shape = (int)((state >> 16) % 4);
                    Rectangle(text, width, x, top, 3, 12);
                    if (shape is 0 or 2)
                    {
                        Rectangle(text, width, x + 6, top, 3, 12);
                    }

                    if (shape is 1 or 2)
                    {
                        Rectangle(text, width, x, top, 9, 3);
                    }

                    if (shape is 0 or 3)
                    {
                        Rectangle(text, width, x, top + 9, 9, 3);
                    }

                    x += 12;
                }

                x += 9;
            }
        }

        return text;
    }

    private static void Rectangle(bool[] text, int width, int left, int top, int w, int h)
    {
        for (int y = top; y < top + h; y++)
        {
            Array.Fill(text, true, (y * width) + left, w);
        }
    }
}
