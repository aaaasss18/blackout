// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

internal static class P22Picture
{
    private const int Size = 540;
    internal const int MaxFileBytes = 24 * 1024 * 1024;
    private static readonly Lazy<byte[]> defaultFrame=new Lazy<byte[]>(DefaultPicture);

    internal static byte[] Load(string path)
    {
        return Read(path, source=>Frame(source,false));
    }

    internal static byte[][] Frames(string path)
    {
        return Read(path,source=>new[]{Frame(source,false),Frame(source,true)});
    }

    private static T Read<T>(string path,Func<Image,T> render)
    {
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > MaxFileBytes) throw new InvalidDataException(Ui.T("Максимальный размер файла — 24 МБ."));
            using (Image source = Image.FromStream(file, true, false))
            {
                if ((long)source.Width * source.Height > 40000000)
                    throw new InvalidDataException(Ui.T("Максимальное разрешение — 40 мегапикселей."));
                Orient(source);
                return render(source);
            }
        }
    }

    internal static byte[] Frame(Image source,bool contain)
    {
        return Render(graphics =>
        {
            graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode=PixelOffsetMode.Half;
            if(contain)
            {
                double scale=Size/(double)Math.Max(source.Width,source.Height);
                float width=(float)(source.Width*scale),height=(float)(source.Height*scale);
                graphics.DrawImage(source,new RectangleF((Size-width)/2,(Size-height)/2,width,height));
            }
            else
            {
                float side=Math.Min(source.Width,source.Height);
                var centre=new RectangleF((source.Width-side)/2,(source.Height-side)/2,side,side);
                graphics.DrawImage(source,new Rectangle(0,0,Size,Size),centre,GraphicsUnit.Pixel);
            }
        });
    }

    private static void Orient(Image image)
    {
        const int orientationTag = 0x112;
        if (!image.PropertyIdList.Contains(orientationTag)) return;
        byte[] value = image.GetPropertyItem(orientationTag).Value;
        if (value.Length < 2) return;
        switch (BitConverter.ToUInt16(value, 0))
        {
            case 2: image.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
            case 3: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
            case 4: image.RotateFlip(RotateFlipType.Rotate180FlipX); break;
            case 5: image.RotateFlip(RotateFlipType.Rotate90FlipX); break;
            case 6: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
            case 7: image.RotateFlip(RotateFlipType.Rotate270FlipX); break;
            case 8: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
        }
    }

    internal static byte[] DefaultPicture()
    {
        return Render(graphics =>
        {
            graphics.Clear(Color.FromArgb(12, 13, 14));
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var muted = new Pen(Color.FromArgb(53, 56, 59), 2))
            using (var accent = new Pen(Color.FromArgb(204, 213, 218), 6))
            using (var bright = new SolidBrush(Color.FromArgb(234, 237, 239)))
            using (var font = new Font("Segoe UI", 27, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = new StringFormat { Alignment = StringAlignment.Center })
            {
                graphics.DrawEllipse(muted, 46, 46, 448, 448);
                graphics.DrawEllipse(muted, 78, 78, 384, 384);
                graphics.DrawArc(accent, 46, 46, 448, 448, 201, 103);
                graphics.DrawArc(accent, 214, 189, 112, 112, -58, 296);
                graphics.DrawLine(accent, 270, 175, 270, 238);
                graphics.DrawString("Blackout", font, bright, new PointF(270, 330), format);
            }
        });
    }

    internal static byte[] SceneFrame(LightStyle style, byte[] jpeg)
    {
        if (style.Mode == LightMode.Solid)
            return Render(graphics => graphics.Clear(Color.FromArgb(style.Red, style.Green, style.Blue)));
        if (style.Mode != LightMode.Picture) throw new ArgumentOutOfRangeException("style");
        byte[] original = jpeg ?? defaultFrame.Value;
        if (style.Rotation == 0) return original;
        using (var stream = new MemoryStream(original))
        using (var image = Image.FromStream(stream))
        {
            image.RotateFlip((RotateFlipType)style.Rotation);
            return Render(graphics => graphics.DrawImageUnscaled(image, 0, 0));
        }
    }

    private static byte[] Render(Action<Graphics> draw)
    {
        using (var bitmap = new Bitmap(Size, Size, PixelFormat.Format24bppRgb))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        using (var stream = new MemoryStream())
        using (var settings = new EncoderParameters(1))
        {
            graphics.Clear(Color.Black);
            draw(graphics);
            settings.Param[0] = new EncoderParameter(Encoder.Quality, 92L);
            var codec = ImageCodecInfo.GetImageEncoders().First(encoder => encoder.FormatID == ImageFormat.Jpeg.Guid);
            bitmap.Save(stream, codec, settings);
            return stream.ToArray();
        }
    }
}
