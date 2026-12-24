using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AITranslate.Core.Platform;

namespace AITranslate.Desktop.Platforms.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsHotkeyService : IPlatformHotkeyService, IDisposable
{
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint WmAppDispatch = 0x8001;
    private const uint PmNoRemove = 0x0000;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly object _startLock = new();
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly Dictionary<string, int> _idToAtom = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Action> _atomToCallback = new();
    private readonly ManualResetEventSlim _threadReady = new(false);

    private Thread? _messageThread;
    private uint _nativeThreadId;
    private int _managedThreadId;
    private int _nextAtom = 1;
    private int _disposed;

    public bool Register(string id, string gesture, Action callback)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(id) || callback is null)
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (!HotkeyParser.TryParse(gesture, out var modifiers, out var key))
        {
            return false;
        }

        if (!TryMapVirtualKey(key, out var virtualKey))
        {
            return false;
        }

        var winModifiers = ToWin32Modifiers(modifiers) | ModNoRepeat;
        if (!EnsureMessageLoopStarted())
        {
            return false;
        }

        return InvokeOnLoopThread(() =>
        {
            if (_idToAtom.TryGetValue(id, out var existingAtom))
            {
                UnregisterHotKey(IntPtr.Zero, existingAtom);
                _idToAtom.Remove(id);
                _atomToCallback.Remove(existingAtom);
            }

            var atom = _nextAtom++;
            if (!RegisterHotKey(IntPtr.Zero, atom, winModifiers, virtualKey))
            {
                return false;
            }

            _idToAtom[id] = atom;
            _atomToCallback[atom] = callback;
            return true;
        });
    }

    public bool Unregister(string id)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(id) || _messageThread is null)
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return InvokeOnLoopThread(() =>
        {
            if (!_idToAtom.Remove(id, out var atom))
            {
                return false;
            }

            _atomToCallback.Remove(atom);
            return UnregisterHotKey(IntPtr.Zero, atom);
        });
    }

    public void UnregisterAll()
    {
        if (Volatile.Read(ref _disposed) != 0 || _messageThread is null || !OperatingSystem.IsWindows())
        {
            return;
        }

        InvokeOnLoopThread(() =>
        {
            UnregisterAllOnLoopThread();
            return true;
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var thread = _messageThread;
        if (thread is not null && _nativeThreadId != 0 && OperatingSystem.IsWindows())
        {
            PostThreadMessageW(_nativeThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            if (Environment.CurrentManagedThreadId != _managedThreadId)
            {
                thread.Join(TimeSpan.FromSeconds(2));
            }
        }

        _threadReady.Dispose();
    }

    private bool EnsureMessageLoopStarted()
    {
        if (_messageThread is not null)
        {
            return _nativeThreadId != 0;
        }

        lock (_startLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (_messageThread is not null)
            {
                return _nativeThreadId != 0;
            }

            var thread = new Thread(MessageLoopMain)
            {
                IsBackground = true,
                Name = "AITranslate.WindowsHotkeyLoop"
            };
            thread.SetApartmentState(ApartmentState.STA);
            _messageThread = thread;
            thread.Start();
        }

        return _threadReady.Wait(TimeSpan.FromSeconds(3)) && _nativeThreadId != 0;
    }

    private void MessageLoopMain()
    {
        _nativeThreadId = GetCurrentThreadId();
        _managedThreadId = Environment.CurrentManagedThreadId;

        // Force creation of the Win32 message queue before accepting PostThreadMessage calls.
        PeekMessageW(out _, IntPtr.Zero, 0, 0, PmNoRemove);
        _threadReady.Set();

        try
        {
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmAppDispatch)
                {
                    DrainCommands();
                }
                else if (msg.message == WmHotkey)
                {
                    var atom = unchecked((int)msg.wParam.ToInt64());
                    if (_atomToCallback.TryGetValue(atom, out var callback))
                    {
                        ThreadPool.QueueUserWorkItem(static state =>
                        {
                            try
                            {
                                ((Action)state!)();
                            }
                            catch
                            {
                                // Never crash background thread on user callback failure.
                            }
                        }, callback);
                    }
                }
            }
        }
        finally
        {
            DrainCommands();
            UnregisterAllOnLoopThread();
        }
    }

    private void DrainCommands()
    {
        while (_commands.TryDequeue(out var command))
        {
            command();
        }
    }

    private void UnregisterAllOnLoopThread()
    {
        foreach (var atom in _idToAtom.Values)
        {
            UnregisterHotKey(IntPtr.Zero, atom);
        }

        _idToAtom.Clear();
        _atomToCallback.Clear();
    }

    private T InvokeOnLoopThread<T>(Func<T> func)
    {
        if (Environment.CurrentManagedThreadId == _managedThreadId)
        {
            return func();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Enqueue(() =>
        {
            try
            {
                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!PostThreadMessageW(_nativeThreadId, WmAppDispatch, IntPtr.Zero, IntPtr.Zero))
        {
            return default!;
        }

        return tcs.Task.Wait(TimeSpan.FromSeconds(2)) && tcs.Task.IsCompletedSuccessfully
            ? tcs.Task.Result
            : default!;
    }

    private static uint ToWin32Modifiers(HotkeyModifiers modifiers)
    {
        uint result = 0;
        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            result |= ModAlt;
        }

        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            result |= ModControl;
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            result |= ModShift;
        }

        if ((modifiers & HotkeyModifiers.Meta) != 0)
        {
            result |= ModWin;
        }

        return result;
    }

    private static bool TryMapVirtualKey(string key, out uint virtualKey)
    {
        virtualKey = 0;
        if (key.Length == 1)
        {
            var ch = key[0];
            if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            {
                virtualKey = ch;
                return true;
            }
        }

        if (key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key[1..], out var fn) && fn is >= 1 and <= 12)
        {
            virtualKey = 0x70u + (uint)(fn - 1);
            return true;
        }

        virtualKey = key switch
        {
            "Space" => 0x20,
            "Tab" => 0x09,
            "Enter" => 0x0D,
            "Escape" => 0x1B,
            _ => 0
        };

        return virtualKey != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
