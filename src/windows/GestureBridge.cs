using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static class GestureBridge
{
    private const int ControlKey = 0x11;
    private const int LeftMouseButton = 0x01;
    private const int RightMouseButton = 0x02;
    private const int SwapMouseButtons = 23;
    private const int DragWidth = 68;
    private const int DragHeight = 69;
    private const uint RootWindow = 2;
    private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static int Main(string[] args)
    {
        if (args.Length > 2) return 2;
        try
        {
            bool startWithWindows = args.Length == 1 && args[0] == "--at-sign-in";
            string mailbox = LocalMailbox(args.Length == 0 || startWithWindows
                ? Path.Combine(Path.GetTempPath(), "wps-zotero-gesture-1.1.json")
                : args[0]);
            string wpsPath = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
            bool ownsMutex;
            using (var singleton = new Mutex(true, MailboxMutexName(mailbox), out ownsMutex))
            {
                if (!ownsMutex) return 0;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(mailbox));
                    EnablePhysicalCoordinates();
                    WatchGesture(mailbox, wpsPath, startWithWindows);
                }
                finally
                {
                    singleton.ReleaseMutex();
                }
            }
            return 0;
        }
        catch (Exception)
        {
            return 1;
        }
    }

    private static string LocalMailbox(string path)
    {
        string root = Path.GetPathRoot(path);
        if (root == null || root.Length != 3 || root[1] != ':')
            throw new ArgumentException("Expected an absolute path on a local drive.", "path");
        DriveType driveType = new DriveInfo(root).DriveType;
        if (driveType != DriveType.Fixed && driveType != DriveType.Ram)
            throw new ArgumentException("Expected an absolute path on a local drive.", "path");
        return Path.GetFullPath(path);
    }

    private static string MailboxMutexName(string mailbox)
    {
        using (var sha = SHA256.Create())
        {
            byte[] key = sha.ComputeHash(Encoding.UTF8.GetBytes(mailbox.ToUpperInvariant()));
            return @"Local\WpsZoteroGesture-" + BitConverter.ToString(key).Replace("-", "");
        }
    }

    private static void WatchGesture(string mailbox, string wpsPath, bool startWithWindows)
    {
        string temporaryFile = mailbox + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool hasPublished = false;
        var clock = Stopwatch.StartNew();
        long lastWpsSeen = 0;
        long nextWpsCheck = 0;
        uint lastProcess = 0;
        IntPtr lastForeground = IntPtr.Zero;
        bool lastProcessWasWps = false;
        bool wasDown = false;
        bool armed = false;
        Point downPoint = default(Point);
        var width = Math.Max(GetSystemMetrics(DragWidth), 3);
        var height = Math.Max(GetSystemMetrics(DragHeight), 3);
        try
        {
            while (true)
            {
                var foreground = GetForegroundWindow();
                uint foregroundProcess;
                GetWindowThreadProcessId(foreground, out foregroundProcess);
                if (foregroundProcess != lastProcess)
                {
                    lastProcess = foregroundProcess;
                    lastProcessWasWps = IsWpsProcess(foregroundProcess, wpsPath);
                }

                long now = clock.ElapsedMilliseconds;
                if (!lastProcessWasWps)
                {
                    lastForeground = IntPtr.Zero;
                    armed = false;
                    if (!startWithWindows && now >= nextWpsCheck)
                    {
                        nextWpsCheck = now + 1500;
                        if (HasWpsWindow(wpsPath)) lastWpsSeen = now;
                        if (now - lastWpsSeen > 12000) return;
                    }
                    Thread.Sleep(startWithWindows ? 125 : 60);
                    continue;
                }

                lastWpsSeen = now;
                int primaryButton = GetSystemMetrics(SwapMouseButtons) == 0
                    ? LeftMouseButton : RightMouseButton;
                bool isDown = GetAsyncKeyState(primaryButton) < 0;
                if (foreground != lastForeground)
                {
                    lastForeground = foreground;
                    armed = false; // Never treat a button already down on focus change as a click.
                }
                else if (isDown && !wasDown)
                {
                    armed = GetAsyncKeyState(ControlKey) < 0
                        && GetCursorPos(out downPoint)
                        && PointIsInWindow(downPoint, foreground);
                }
                else if (armed)
                {
                    Point point;
                    if (!GetCursorPos(out point) || Math.Abs(point.X - downPoint.X) > width
                        || Math.Abs(point.Y - downPoint.Y) > height)
                    {
                        armed = false;
                    }
                    else if (!isDown && wasDown)
                    {
                        armed = false;
                        if (GetForegroundWindow() == foreground && PointIsInWindow(point, foreground))
                            hasPublished |= TryPublish(mailbox, temporaryFile, point);
                    }
                }
                wasDown = isDown;
                Thread.Sleep(8);
            }
        }
        finally
        {
            DeleteIfPresent(temporaryFile);
            if (hasPublished) DeleteIfPresent(mailbox);
        }
    }

    private static bool PointIsInWindow(Point point, IntPtr window)
    {
        return GetAncestor(WindowFromPoint(point), RootWindow) == window;
    }

    private static bool HasWpsWindow(string expectedPath)
    {
        bool found = false;
        foreach (var process in Process.GetProcessesByName("wps"))
        {
            using (process)
            {
                if (!found)
                {
                    try
                    {
                        found = process.MainWindowHandle != IntPtr.Zero && MatchesWpsPath(process, expectedPath);
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
        }
        return found;
    }

    private static bool IsWpsProcess(uint id, string expectedPath)
    {
        if (id == 0) return false;
        try
        {
            using (var process = Process.GetProcessById((int)id))
                return process.ProcessName.Equals("wps", StringComparison.OrdinalIgnoreCase)
                    && MatchesWpsPath(process, expectedPath);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool MatchesWpsPath(Process process, string expectedPath)
    {
        if (expectedPath != null)
            return process.MainModule.FileName.Equals(expectedPath, StringComparison.OrdinalIgnoreCase);
        var version = process.MainModule.FileVersionInfo;
        return IsWpsVendor(version.CompanyName) || IsWpsVendor(version.ProductName);
    }

    private static bool IsWpsVendor(string value)
    {
        return value != null
            && (value.IndexOf("Kingsoft", StringComparison.OrdinalIgnoreCase) >= 0
                || value.IndexOf("WPS", StringComparison.OrdinalIgnoreCase) >= 0
                || value.IndexOf("\u91D1\u5C71\u529E\u516C", StringComparison.Ordinal) >= 0);
    }

    private static bool TryPublish(string mailbox, string temporaryFile, Point point)
    {
        long time = (DateTime.UtcNow.Ticks - Epoch.Ticks) / TimeSpan.TicksPerMillisecond;
        string json = string.Format(CultureInfo.InvariantCulture,
            "{{\"x\":{0},\"y\":{1},\"time\":{2}}}", point.X, point.Y, time);
        try
        {
            File.WriteAllText(temporaryFile, json, new UTF8Encoding(false));
            if (File.Exists(mailbox)) File.Replace(temporaryFile, mailbox, null);
            else File.Move(temporaryFile, mailbox);
            return true;
        }
        catch (IOException)
        {
            // A concurrent reader may hold the prior signal open. Keep that signal intact.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            DeleteIfPresent(temporaryFile);
        }
    }

    private static void DeleteIfPresent(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void EnablePhysicalCoordinates()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
        catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
}
