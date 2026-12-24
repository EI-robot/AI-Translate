using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsSelectionService : IPlatformSelectionService
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;

    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkC = 0x43;

    private readonly IPlatformClipboardService _clipboard;

    public WindowsSelectionService(IPlatformClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public Task<string?> CaptureSelectedTextAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<string?>(null);
        }

        return ClipboardSelectionCapture.CaptureAsync(
            _clipboard,
            SendCtrlCAsync,
            cancellationToken: cancellationToken);
    }

    private static async Task SendCtrlCAsync(CancellationToken cancellationToken)
    {
        // Brief yield so any global hotkey modifier key release settles before synthesizing Ctrl+C.
        await Task.Delay(35, cancellationToken).ConfigureAwait(false);

        var inputs = new List<INPUT>(8);

        // Release any held modifier keys so Ctrl+C is not interpreted as Ctrl+Alt+C or Ctrl+Shift+C.
        AddKeyUpIfDown(inputs, VkMenu);
        AddKeyUpIfDown(inputs, VkShift);
        AddKeyUpIfDown(inputs, VkLWin);
        AddKeyUpIfDown(inputs, VkRWin);

        inputs.Add(CreateKeyInput(VkControl, keyUp: false));
        inputs.Add(CreateKeyInput(VkC, keyUp: false));
        inputs.Add(CreateKeyInput(VkC, keyUp: true));
        inputs.Add(CreateKeyInput(VkControl, keyUp: true));

        var array = inputs.ToArray();
        _ = SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
    }

    private static void AddKeyUpIfDown(List<INPUT> inputs, ushort vk)
    {
        if ((GetAsyncKeyState(vk) & 0x8000) != 0)
        {
            inputs.Add(CreateKeyInput(vk, keyUp: true));
        }
    }

    private static INPUT CreateKeyInput(ushort vk, bool keyUp) =>
        new()
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = keyUp ? KeyEventFKeyUp : 0u,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;

        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
