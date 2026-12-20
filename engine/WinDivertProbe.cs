using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NeVZapret.Engine;

public enum WinDivertDeviceState { NotAvailable, Available, CheckFailed }

public static class WinDivertProbe
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    public static (WinDivertDeviceState State, string Details) CheckDevice()
    {
        if (!OperatingSystem.IsWindows())
            return (WinDivertDeviceState.CheckFailed, "Проверка устройства доступна только в Windows.");

        var handle = CreateFile(@"\\.\WinDivert", GenericRead | GenericWrite, 3,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle != InvalidHandleValue)
        {
            CloseHandle(handle);
            return (WinDivertDeviceState.Available, "Устройство WinDivert отвечает на открытие дескриптора.");
        }

        var error = Marshal.GetLastWin32Error();
        var details = new Win32Exception(error).Message;
        return (WinDivertDeviceState.NotAvailable, $"Устройство WinDivert сейчас недоступно: {details} (код {error}). Это не доказывает неисправность файлов драйвера.");
    }
}
