using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

static class MakeRoboIcon
{
    static void Main(string[] args)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        using (var source = Image.FromFile(args[0]))
        using (var output = new BinaryWriter(File.Create(args[1])))
        {
            var frames = sizes.Select(size => Render(source, size)).ToArray();
            output.Write((ushort)0);
            output.Write((ushort)1);
            output.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                output.Write((byte)(sizes[i] % 256));
                output.Write((byte)(sizes[i] % 256));
                output.Write((ushort)0);
                output.Write((ushort)1);
                output.Write((ushort)32);
                output.Write(frames[i].Length);
                output.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var frame in frames) output.Write(frame);
        }
    }

    static byte[] Render(Image source, int size)
    {
        using (var square = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(square))
        using (var bytes = new MemoryStream())
        using (var frame = new BinaryWriter(bytes))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, new Rectangle(0, 0, size, size));
            int maskStride = ((size + 31) / 32) * 4;
            byte[] mask = new byte[maskStride * size];
            frame.Write(40);
            frame.Write(size);
            frame.Write(size * 2);
            frame.Write((ushort)1);
            frame.Write((ushort)32);
            frame.Write(0);
            frame.Write(0);
            frame.Write(0);
            frame.Write(0);
            frame.Write(0);
            frame.Write(0);
            for (int row = 0; row < size; row++)
                for (int col = 0; col < size; col++)
                {
                    Color pixel = square.GetPixel(col, size - row - 1);
                    frame.Write(pixel.ToArgb());
                    if (pixel.A == 0)
                        mask[row * maskStride + col / 8] |= (byte)(128 >> (col % 8));
                }
            frame.Write(mask);
            frame.Flush();
            return bytes.ToArray();
        }
    }
}
