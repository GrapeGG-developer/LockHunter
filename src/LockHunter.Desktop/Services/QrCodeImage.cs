using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.QrCode;

namespace LockHunter.Desktop.Services;

/// <summary>Рисует QR-код строки привязки из матрицы ZXing в WriteableBitmap (без System.Drawing).</summary>
public static class QrCodeImage
{
    public static BitmapSource Build(string text)
    {
        var writer = new QRCodeWriter();
        ZXing.Common.BitMatrix matrix = writer.encode(text, BarcodeFormat.QR_CODE, 0, 0);
        int modules = matrix.Width;
        const int quiet = 4;
        const int scale = 9;
        int total = modules + quiet * 2;
        int size = total * scale;

        var wb = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255; pixels[i + 1] = 255; pixels[i + 2] = 255; pixels[i + 3] = 255; // белый фон
        }

        for (int my = 0; my < modules; my++)
        {
            for (int mx = 0; mx < modules; mx++)
            {
                if (!matrix[mx, my]) continue; // true = чёрный модуль
                int x0 = (mx + quiet) * scale;
                int y0 = (my + quiet) * scale;
                for (int y = y0; y < y0 + scale; y++)
                {
                    int row = y * size * 4;
                    for (int x = x0; x < x0 + scale; x++)
                    {
                        int idx = row + x * 4;
                        pixels[idx] = 20; pixels[idx + 1] = 16; pixels[idx + 2] = 40; pixels[idx + 3] = 255;
                    }
                }
            }
        }
        wb.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        wb.Freeze();
        return wb;
    }
}
