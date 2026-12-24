using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AITranslate.Core.Platform;
using AITranslate.Desktop.Views;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace AITranslate.Desktop.Platforms.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsScreenCaptureService : IPlatformScreenCaptureService
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private const uint Srccopy = 0x00CC0020;
    private const uint Captureblt = 0x40000000;
    private const uint BiRgb = 0;
    private const uint DibRgbColors = 0;

    public async Task<byte[]?> CaptureRegionPngAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var virtualBounds = GetVirtualScreenBounds();
        var overlay = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var window = new ScreenCaptureOverlayWindow(virtualBounds);
            window.Show();
            return window;
        });

        var selectedRegion = await overlay.WaitForSelectionAsync(cancellationToken).ConfigureAwait(false);
        if (selectedRegion is null || selectedRegion.Value.Width <= 0 || selectedRegion.Value.Height <= 0)
        {
            return null;
        }

        // Allow the Windows compositor to remove the overlay before capturing the desktop underneath.
        await Task.Delay(80, cancellationToken).ConfigureAwait(false);

        return CaptureRegionToPngBytes(selectedRegion.Value);
    }

    private static PixelRect GetVirtualScreenBounds()
    {
        var x = GetSystemMetrics(SmXVirtualScreen);
        var y = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        return new PixelRect(x, y, width, height);
    }

    private static byte[]? CaptureRegionToPngBytes(PixelRect rect)
    {
        var width = rect.Width;
        var height = rect.Height;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return null;
        }

        var memDc = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        var oldObject = IntPtr.Zero;

        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
            {
                return null;
            }

            hBitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (hBitmap == IntPtr.Zero)
            {
                return null;
            }

            oldObject = SelectObject(memDc, hBitmap);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, rect.X, rect.Y, Srccopy | Captureblt))
            {
                return null;
            }

            var stride = width * 4;
            var pixels = new byte[stride * height];
            var bitmapInfo = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB so rows match WriteableBitmap layout directly.
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BiRgb,
                    biSizeImage = (uint)pixels.Length
                }
            };

            var scanLines = GetDIBits(
                memDc,
                hBitmap,
                0,
                (uint)height,
                pixels,
                ref bitmapInfo,
                DibRgbColors);

            if (scanLines == 0)
            {
                return null;
            }

            using var bitmap = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);

            using (var frameBuffer = bitmap.Lock())
            {
                if (frameBuffer.RowBytes == stride)
                {
                    Marshal.Copy(pixels, 0, frameBuffer.Address, pixels.Length);
                }
                else
                {
                    for (var row = 0; row < height; row++)
                    {
                        var destPtr = IntPtr.Add(frameBuffer.Address, row * frameBuffer.RowBytes);
                        Marshal.Copy(pixels, row * stride, destPtr, stride);
                    }
                }
            }

            using var output = new MemoryStream();
            bitmap.Save(output);
            return output.ToArray();
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldObject != IntPtr.Zero)
            {
                SelectObject(memDc, oldObject);
            }

            if (hBitmap != IntPtr.Zero)
            {
                DeleteObject(hBitmap);
            }

            if (memDc != IntPtr.Zero)
            {
                DeleteDC(memDc);
            }

            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr hdc,
        int x,
        int y,
        int cx,
        int cy,
        IntPtr hdcSrc,
        int x1,
        int y1,
        uint rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbm,
        uint start,
        uint cLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFO lpbmi,
        uint usage);
}
