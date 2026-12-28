using System;
using System.Runtime.InteropServices;

namespace Rise.App.Player.Services;

/// <summary>Tells how long the user has left the mouse and keyboard alone, to do work when it will not be noticed.</summary>
internal static class UserInput
{
    internal static TimeSpan Since
    {
        get
        {
            var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            // The clock wraps, and so does the difference.
            return GetLastInputInfo(ref input) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Time)) : TimeSpan.MaxValue;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput input);
}
